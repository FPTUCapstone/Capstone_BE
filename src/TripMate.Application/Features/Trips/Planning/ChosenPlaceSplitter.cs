using TripMate.Application.Features.Scheduling.Common;

namespace TripMate.Application.Features.Trips.Planning;

/// <summary>Spreads the places the traveler chose over the days of a trip.</summary>
internal static class ChosenPlaceSplitter
{
    private const int MaxPerDay = Create.CreateTripCommand.MaxChosenPlacesPerDay;

    /// <summary>
    /// Day number to chosen place ids. Places near each other share a day and a day only receives places open on
    /// its weekday, and whose visit fits its hours when the trip has such a day (QA 2026-12-18, BUG-08: a night market
    /// went to the day that ends at 18:00). A place closed on every day of the trip is not in the result.
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<long>> Split(
        IReadOnlyList<TripDayFrame> days,
        IReadOnlyList<GenerationCandidate> chosen)
    {
        var usableDays = chosen.ToDictionary(place => place.Id, place => UsableDays(place, days));
        var places = chosen
            .Where(place => usableDays[place.Id].Length > 0)
            .OrderBy(place => usableDays[place.Id].Length)
            .ThenBy(place => place.Id)
            .ToArray();
        var centres = Seed(days, places, usableDays);
        var result = days.ToDictionary(day => day.DayNo, _ => new List<long>());
        var evenShare = Math.Min(MaxPerDay, (places.Length + days.Count - 1) / days.Count);
        foreach (var place in places)
        {
            var usable = usableDays[place.Id];
            var withRoom = usable.Where(day => result[day.DayNo].Count < evenShare).ToArray();
            if (withRoom.Length == 0)
            {
                // The weekdays leave no choice: go above the even share, never above the per-day limit.
                withRoom = usable.Where(day => result[day.DayNo].Count < MaxPerDay).ToArray();
            }

            var target = withRoom
                .OrderBy(day => centres.TryGetValue(day.DayNo, out var centre)
                    ? TripGeography.Kilometers(place.Location, centre)
                    : decimal.MaxValue)
                .ThenBy(day => day.DayNo)
                .FirstOrDefault();
            if (target is not null)
            {
                result[target.DayNo].Add(place.Id);
            }
        }

        return result.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<long>)pair.Value);
    }

    private static TripDayFrame[] UsableDays(GenerationCandidate place, IReadOnlyList<TripDayFrame> days)
    {
        var fitting = days.Where(day => TripGeography.FitsDay(place, day)).ToArray();
        return fitting.Length > 0
            ? fitting
            : days.Where(day => TripGeography.IsOpenOn(place, day.Date)).ToArray();
    }

    /// <summary>
    /// Moves places away from a day that does not fit, to a day that still fits after receiving them. The place
    /// whose removal lets the day end earliest is tried first; when no day has room, two places change days if both
    /// days fit afterwards. A day nothing can leave keeps its places.
    /// </summary>
    /// <param name="minimumPerDay">Places a day keeps even when they do not fit; 1 when nothing else could fill it.</param>
    public static async Task<IReadOnlyDictionary<int, IReadOnlyList<long>>> RebalanceAsync(
        IReadOnlyDictionary<int, IReadOnlyList<long>> split,
        IReadOnlyList<TripDayFrame> days,
        IReadOnlyList<GenerationCandidate> chosen,
        Func<int, IReadOnlyList<long>, CancellationToken, Task<DateTimeOffset?>> tryFit,
        CancellationToken ct,
        int minimumPerDay = 0)
    {
        var byId = chosen.ToDictionary(place => place.Id);
        var result = days.ToDictionary(
            day => day.DayNo,
            day => split.TryGetValue(day.DayNo, out var ids) ? ids.ToList() : []);
        foreach (var day in days)
        {
            var ids = result[day.DayNo];
            while (ids.Count > minimumPerDay && await tryFit(day.DayNo, ids.ToArray(), ct) is null)
            {
                if (!await MoveOneAsync(day, days, result, byId, tryFit, ct)
                    && !await SwapOneAsync(day, days, result, byId, tryFit, ct))
                {
                    break;
                }
            }
        }

        return result.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<long>)pair.Value);
    }

    private static async Task<bool> MoveOneAsync(
        TripDayFrame from,
        IReadOnlyList<TripDayFrame> days,
        Dictionary<int, List<long>> result,
        Dictionary<long, GenerationCandidate> byId,
        Func<int, IReadOnlyList<long>, CancellationToken, Task<DateTimeOffset?>> tryFit,
        CancellationToken ct)
    {
        var endWithout = new List<(long Id, DateTimeOffset End)>();
        foreach (var id in result[from.DayNo])
        {
            var rest = result[from.DayNo].Where(other => other != id).ToArray();
            var end = rest.Length == 0 ? from.StartAtUtc : await tryFit(from.DayNo, rest, ct);
            endWithout.Add((id, end ?? DateTimeOffset.MaxValue));
        }

        foreach (var (id, _) in endWithout.OrderBy(entry => entry.End).ThenBy(entry => entry.Id))
        {
            var place = byId[id];
            var targets = days
                .Where(day => day.DayNo != from.DayNo
                    && result[day.DayNo].Count < MaxPerDay
                    && TripGeography.IsOpenOn(place, day.Date))
                .OrderBy(day => TripGeography.Kilometers(
                    place.Location,
                    result[day.DayNo].Count == 0
                        ? day.Start
                        : TripGeography.Centre(result[day.DayNo].Select(other => byId[other].Location).ToArray())))
                .ThenBy(day => day.DayNo)
                .ToArray();
            foreach (var target in targets)
            {
                if (await tryFit(target.DayNo, result[target.DayNo].Append(id).ToArray(), ct) is null)
                {
                    continue;
                }

                result[from.DayNo].Remove(id);
                result[target.DayNo].Add(id);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Exchanges one place of the day that does not fit with one of another day, the nearest pair first. Both days must
    /// fit afterwards, so a day is never repaired by breaking another one.
    /// </summary>
    private static async Task<bool> SwapOneAsync(
        TripDayFrame from,
        IReadOnlyList<TripDayFrame> days,
        Dictionary<int, List<long>> result,
        Dictionary<long, GenerationCandidate> byId,
        Func<int, IReadOnlyList<long>, CancellationToken, Task<DateTimeOffset?>> tryFit,
        CancellationToken ct)
    {
        var pairs = days
            .Where(day => day.DayNo != from.DayNo)
            .SelectMany(day => result[from.DayNo].SelectMany(
                leaving => result[day.DayNo].Select(arriving => (Day: day, Leaving: leaving, Arriving: arriving))))
            .Where(pair => TripGeography.IsOpenOn(byId[pair.Leaving], pair.Day.Date)
                && TripGeography.IsOpenOn(byId[pair.Arriving], from.Date))
            .OrderBy(pair => TripGeography.Kilometers(byId[pair.Leaving].Location, byId[pair.Arriving].Location))
            .ThenBy(pair => pair.Day.DayNo)
            .ThenBy(pair => pair.Leaving)
            .ThenBy(pair => pair.Arriving)
            .ToArray();
        foreach (var (day, leaving, arriving) in pairs)
        {
            var fromIds = result[from.DayNo].Where(id => id != leaving).Append(arriving).ToArray();
            var dayIds = result[day.DayNo].Where(id => id != arriving).Append(leaving).ToArray();
            if (await tryFit(from.DayNo, fromIds, ct) is null || await tryFit(day.DayNo, dayIds, ct) is null)
            {
                continue;
            }

            result[from.DayNo].Remove(leaving);
            result[from.DayNo].Add(arriving);
            result[day.DayNo].Remove(arriving);
            result[day.DayNo].Add(leaving);
            return true;
        }

        return false;
    }

    private static Dictionary<int, RoutePoint> Seed(
        IReadOnlyList<TripDayFrame> days,
        IReadOnlyList<GenerationCandidate> places,
        IReadOnlyDictionary<long, TripDayFrame[]> usableDays)
    {
        var centres = new Dictionary<int, RoutePoint>();
        var unused = places.ToList();
        while (centres.Count < days.Count && unused.Count > 0)
        {
            var seed = TripGeography.Farthest(unused, centres.Values)!;
            unused.Remove(seed);
            var free = days.Where(day => !centres.ContainsKey(day.DayNo)).ToArray();
            var day = free.FirstOrDefault(item => usableDays[seed.Id].Contains(item)) ?? free[0];
            centres[day.DayNo] = seed.Location;
        }

        return centres;
    }
}