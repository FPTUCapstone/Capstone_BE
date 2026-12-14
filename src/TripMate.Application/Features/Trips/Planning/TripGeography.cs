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