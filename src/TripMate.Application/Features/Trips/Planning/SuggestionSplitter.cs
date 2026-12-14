using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Constants;

namespace TripMate.Application.Features.Trips.Planning;

/// <summary>Gives each day its own pool of suggestions, so one place is never proposed on two days.</summary>
internal static class SuggestionSplitter
{
    /// <summary>
    /// Day number to suggestion ids, in ranking order. A day without chosen places first gets one place open on
    /// it, so a small pool does not leave it empty. A day never holds more than
    /// <paramref name="maxCandidatesPerDay"/> places, chosen ones included.
    /// A place goes first to a day still short of its even share of that place's diversity group, so every day
    /// gets a mix: the daily diversity caps would leave a day of one kind mostly empty.
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<long>> Split(
        IReadOnlyList<TripDayFrame> days,
        IReadOnlyDictionary<int, IReadOnlyList<long>> chosenByDay,
        IReadOnlyList<GenerationCandidate> chosen,
        IReadOnlyList<GenerationCandidate> rankedSuggestions,
        int maxCandidatesPerDay)
    {
        var chosenById = chosen.ToDictionary(place => place.Id);
        var pool = rankedSuggestions
            .Where(place => !chosenById.ContainsKey(place.Id)
                && days.Any(day => TripGeography.IsOpenOn(place, day.Date)))
            .DistinctBy(place => place.Id)
            .ToArray();
        var chosenCount = days.ToDictionary(
            day => day.DayNo,
            day => chosenByDay.TryGetValue(day.DayNo, out var ids) ? ids.Count : 0);
        var centres = Centres(days, chosenByDay, chosenById, pool);
        var result = days.ToDictionary(day => day.DayNo, _ => new List<long>());
        var used = new HashSet<long>();

        bool HasRoom(int dayNo) => chosenCount[dayNo] + result[dayNo].Count < maxCandidatesPerDay;

        foreach (var day in days.Where(day => chosenCount[day.DayNo] == 0))
        {
            var first = pool.FirstOrDefault(place =>
                !used.Contains(place.Id) && TripGeography.IsOpenOn(place, day.Date));
            if (first is not null && HasRoom(day.DayNo))
            {
                result[day.DayNo].Add(first.Id);
                used.Add(first.Id);
            }
        }

        static string GroupOf(GenerationCandidate place) => PoiCategoryNames.GetDiversityGroup(place.CategoryName);

        int EvenShare(int count) => (count + days.Count - 1) / days.Count;

        var evenShare = EvenShare(pool.Length);
        var groupShare = pool
            .GroupBy(GroupOf, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => EvenShare(group.Count()), StringComparer.OrdinalIgnoreCase);
        var poolById = pool.ToDictionary(place => place.Id);

        bool HasGroupRoom(int dayNo, string group) =>
            result[dayNo].Count(id => string.Equals(GroupOf(poolById[id]), group, StringComparison.OrdinalIgnoreCase))
                < groupShare[group];

        foreach (var place in pool.Where(place => !used.Contains(place.Id)))
        {
            var open = days
                .Where(day => HasRoom(day.DayNo) && TripGeography.IsOpenOn(place, day.Date))
                .ToArray();
            var group = GroupOf(place);
            var target = open
                .Where(day => result[day.DayNo].Count < evenShare && HasGroupRoom(day.DayNo, group))
                .OrderBy(day => centres.TryGetValue(day.DayNo, out var centre)
                    ? TripGeography.Kilometers(place.Location, centre)
                    : decimal.MaxValue)
                .ThenBy(day => day.DayNo)
                .FirstOrDefault()
                ?? open
                    .OrderBy(day => chosenCount[day.DayNo] + result[day.DayNo].Count)
                    .ThenBy(day => day.DayNo)
                    .FirstOrDefault();
            if (target is not null)
            {
                result[target.DayNo].Add(place.Id);
            }
        }

        return result.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<long>)pair.Value);
    }

    private static Dictionary<int, RoutePoint> Centres(
        IReadOnlyList<TripDayFrame> days,
        IReadOnlyDictionary<int, IReadOnlyList<long>> chosenByDay,
        Dictionary<long, GenerationCandidate> chosenById,
        IReadOnlyList<GenerationCandidate> pool)
    {
        var centres = new Dictionary<int, RoutePoint>();
        foreach (var day in days)
        {
            if (chosenByDay.TryGetValue(day.DayNo, out var ids) && ids.Count > 0)
            {
                centres[day.DayNo] = TripGeography.Centre(ids.Select(id => chosenById[id].Location).ToArray());
            }
        }

        foreach (var day in days.Where(day => !centres.ContainsKey(day.DayNo)))
        {
            var seed = TripGeography.Farthest(
                pool.Where(place => TripGeography.IsOpenOn(place, day.Date)),
                centres.Values);
            if (seed is not null)
            {
                centres[day.DayNo] = seed.Location;
            }
        }

        return centres;
    }
}