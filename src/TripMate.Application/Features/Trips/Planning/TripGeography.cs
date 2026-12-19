using TripMate.Application.Common.Geo;
using TripMate.Application.Features.Scheduling.Common;

namespace TripMate.Application.Features.Trips.Planning;

/// <summary>Straight-line distance and weekday rules shared by the trip splitters.</summary>
internal static class TripGeography
{
    public static decimal Kilometers(RoutePoint first, RoutePoint second) =>
        GeoDistance.EquirectangularKilometers(first.Latitude, first.Longitude, second.Latitude, second.Longitude);

    /// <summary>A weekday without opening hours means closed, as the schedule evaluator reads it.</summary>
    public static bool IsOpenOn(GenerationCandidate place, DateOnly date) =>
        place.OpeningHours.Any(hours => hours.DayOfWeek == (byte)date.DayOfWeek);

    /// <summary>
    /// True when the place can be visited inside the day's hours: it is open that weekday and a whole visit fits between
    /// the later of both openings and the earlier of both ends. Roads are not counted, so it is only a first sieve.
    /// </summary>
    public static bool FitsDay(GenerationCandidate place, TripDayFrame day) =>
        place.OpeningHours.Any(hours =>
        {
            if (hours.DayOfWeek != (byte)day.Date.DayOfWeek)
            {
                return false;
            }

            var dayEnd = day.StartTime.ToTimeSpan() + TimeSpan.FromMinutes(day.AvailableMinutes);
            var from = Max(hours.OpenTime.ToTimeSpan(), day.StartTime.ToTimeSpan());
            var to = Min(hours.CloseTime.ToTimeSpan(), dayEnd);
            return to - from >= TimeSpan.FromMinutes(place.VisitDurationMinutes);
        });

    private static TimeSpan Max(TimeSpan first, TimeSpan second) => first > second ? first : second;

    private static TimeSpan Min(TimeSpan first, TimeSpan second) => first < second ? first : second;

    public static RoutePoint Centre(IReadOnlyCollection<RoutePoint> points) =>
        new(points.Average(point => point.Latitude), points.Average(point => point.Longitude));

    /// <summary>The place farthest from every existing centre; the first one when there is no centre yet.</summary>
    public static GenerationCandidate? Farthest(
        IEnumerable<GenerationCandidate> places,
        IReadOnlyCollection<RoutePoint> centres) =>
        centres.Count == 0
            ? places.FirstOrDefault()
            : places.MaxBy(place => centres.Min(centre => Kilometers(place.Location, centre)));
}