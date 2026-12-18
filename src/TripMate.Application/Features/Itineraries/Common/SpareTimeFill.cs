using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Geo;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.Common;

/// <summary>
/// UC-10 draft overflow: fills spare time before the end of the traveler's window with places along the route
/// ("New" stops). Places come from a corridor around each leg, the first leg first, and are ranked by the traveler's
/// preferences and behavior; the chosen stops keep their order.
/// </summary>
public static class SpareTimeFill
{
    /// <summary>Spare time below this is left as it is.</summary>
    public const int MinSpareMinutes = 60;

    /// <summary>The upper bound of places tried in one fill, so a fill stays one routing call.</summary>
    public const int MaxFillCandidates = 20;

    /// <summary>Minutes from the local start time to midnight of the starting day: the latest return of a trip.</summary>
    public static int MinutesUntilMidnight(DateTimeOffset startAtUtc, TimeZoneInfo timeZone)
    {
        var local = TimeZoneInfo.ConvertTime(startAtUtc, timeZone);
        return (int)Math.Floor((TimeSpan.FromDays(1) - local.TimeOfDay).TotalMinutes);
    }

    /// <summary>Straight-line distance in kilometres from a place to the segment between two route points.</summary>
    public static double DistanceToSegmentKm(RoutePoint place, RoutePoint from, RoutePoint to)
    {
        var latitudeRadians = (double)(from.Latitude + to.Latitude) / 2d * Math.PI / 180d;
        (double X, double Y) Project(RoutePoint point) => (
            (double)point.Longitude * 111.320d * Math.Cos(latitudeRadians),
            (double)point.Latitude * 110.574d);

        var p = Project(place);
        var a = Project(from);
        var b = Project(to);
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = (dx * dx) + (dy * dy);
        var t = lengthSquared == 0d
            ? 0d
            : Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / lengthSquared, 0d, 1d);
        var offsetX = a.X + (t * dx) - p.X;
        var offsetY = a.Y + (t * dy) - p.Y;
        return Math.Sqrt((offsetX * offsetX) + (offsetY * offsetY));
    }

    /// <summary>The first leg (0 = start to the first stop) the place lies along, or null when it is off the route.</summary>
    public static int? CorridorTier(IReadOnlyList<RoutePoint> route, RoutePoint place, double corridorKm)
    {
        for (var leg = 0; leg < route.Count - 1; leg++)
        {
            if (DistanceToSegmentKm(place, route[leg], route[leg + 1]) <= corridorKm)
            {
                return leg;
            }
        }

        return null;
    }

    /// <summary>
    /// Straight-line kilometres a place adds to the route at its cheapest leg (going to it and on instead of straight
    /// on), or null when it lies more than <paramref name="corridorKm"/> from every leg.
    /// </summary>
    public static double? CorridorDetourKm(IReadOnlyList<RoutePoint> route, RoutePoint place, double corridorKm)
    {
        if (CorridorTier(route, place, corridorKm) is null)
        {
            return null;
        }

        var best = double.MaxValue;
        for (var leg = 0; leg < route.Count - 1; leg++)
        {
            var detour = Kilometers(route[leg], place) + Kilometers(place, route[leg + 1])
                - Kilometers(route[leg], route[leg + 1]);
            best = Math.Min(best, detour);
        }

        return Math.Max(0d, best);
    }

    private static readonly IReadOnlyDictionary<string, int> EmptyGroupCounts =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlySet<string> EmptyLovedCategories =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Counts existing stops by canonical diversity group.</summary>
    public static Dictionary<string, int> CountDiversityGroups(IEnumerable<string?> categoryNames)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var categoryName in categoryNames)
        {
            var group = PoiCategoryNames.GetDiversityGroup(categoryName);
            counts[group] = counts.GetValueOrDefault(group) + 1;
        }

        return counts;
    }

    /// <summary>Returns true when adding a POI in <paramref name="categoryName"/> stays below its diversity cap.</summary>
    public static bool CanAddUnderDiversityCap(
        string? categoryName,
        IReadOnlyDictionary<string, int> groupCounts,
        DiversityCapOptions diversityCaps,
        IReadOnlySet<string> lovedCategories)
    {
        var group = PoiCategoryNames.GetDiversityGroup(categoryName);
        var isLoved = PoiCategoryNames.IsDiversityGroupLoved(group, lovedCategories);
        var cap = diversityCaps.GetBaseCap(group, isLoved);
        return groupCounts.GetValueOrDefault(group) < cap;
    }

    /// <summary>
    /// Tries the ranked places one by one, each at the position that adds the least distance, and keeps one when the
    /// whole trip still returns before the window ends. Stops once less than <see cref="MinSpareMinutes"/> is left.
    /// </summary>
    /// <param name="schedule">Schedules an ordered list of stops within the window; null when it does not fit.</param>
    /// <returns>The filled stops and plan, or null when nothing was added.</returns>
    public static async Task<FillResult?> FillAsync(
        DateTimeOffset windowEndUtc,
        RoutePoint start,
        RoutePoint end,
        IReadOnlyList<ItineraryStop> stops,
        GeneratedItineraryPlan plan,
        IReadOnlyList<long> rankedPlaceIds,
        IReadOnlyDictionary<long, RoutePoint> locations,
        int maxStops,
        Func<IReadOnlyList<ItineraryStop>, CancellationToken, Task<GeneratedItineraryPlan?>> schedule,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<long, string?>? categoryByPoiId = null,
        DiversityCapOptions? diversityCaps = null,
        IReadOnlySet<string>? lovedCategories = null,
        int? maxAdditions = null)
    {
        var current = stops.ToList();
        var added = new HashSet<long>();
        var addedOrder = new List<long>();
        var detourMinutesByPoiId = new Dictionary<long, int>();
        var groupCounts = categoryByPoiId is not null
            ? CountDiversityGroups(stops.Select(stop => categoryByPoiId.GetValueOrDefault(stop.PoiId)))
            : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var effectiveLoved = lovedCategories ?? EmptyLovedCategories;

        foreach (var placeId in rankedPlaceIds)
        {
            if ((windowEndUtc - plan.EndAtUtc).TotalMinutes < MinSpareMinutes
                || current.Count >= maxStops
                || (maxAdditions.HasValue && added.Count >= maxAdditions.Value))
            {
                break;
            }

            if (current.Any(stop => stop.PoiId == placeId) || !locations.TryGetValue(placeId, out var location))
            {
                continue;
            }

            string? candidateCategory = null;
            if (categoryByPoiId is not null)
            {
                candidateCategory = categoryByPoiId.GetValueOrDefault(placeId);
                if (diversityCaps is not null
                    && !CanAddUnderDiversityCap(candidateCategory, groupCounts, diversityCaps, effectiveLoved))
                {
                    continue;
                }
            }

            var index = BestInsertIndex(current, locations, start, end, location);
            var trial = current.ToList();
            // The new stop continues the leg it splits, so it keeps that leg's transport.
            trial.Insert(index, new ItineraryStop(placeId, index > 0 ? current[index - 1].TransportModeToNext : null));
            var trialPlan = await schedule(trial, cancellationToken);
            if (trialPlan is not null && trialPlan.EndAtUtc <= windowEndUtc)
            {
                detourMinutesByPoiId[placeId] = (int)Math.Round((trialPlan.EndAtUtc - plan.EndAtUtc).TotalMinutes);
                current = trial;
                plan = trialPlan;
                added.Add(placeId);
                addedOrder.Add(placeId);
                if (categoryByPoiId is not null)
                {
                    var group = PoiCategoryNames.GetDiversityGroup(candidateCategory);
                    groupCounts[group] = groupCounts.GetValueOrDefault(group) + 1;
                }
            }
        }

        return added.Count == 0
            ? null
            : new FillResult(current, plan, added, addedOrder, detourMinutesByPoiId);
    }

    internal static int BestInsertIndex(
        IReadOnlyList<ItineraryStop> stops,
        IReadOnlyDictionary<long, RoutePoint> locations,
        RoutePoint start,
        RoutePoint end,
        RoutePoint place)
    {
        var bestIndex = stops.Count;
        var bestDetour = double.MaxValue;
        for (var index = 0; index <= stops.Count; index++)
        {
            var before = index == 0 ? start : locations[stops[index - 1].PoiId];
            var after = index == stops.Count ? end : locations[stops[index].PoiId];
            var detour = Kilometers(before, place) + Kilometers(place, after) - Kilometers(before, after);
            if (detour < bestDetour)
            {
                bestDetour = detour;
                bestIndex = index;
            }
        }

        return bestIndex;
    }

    private static double Kilometers(RoutePoint from, RoutePoint to) =>
        (double)GeoDistance.EquirectangularKilometers(from.Latitude, from.Longitude, to.Latitude, to.Longitude);

    /// <summary>
    /// Active, planning-ready places along the route that the planner may add on its own (no hotel, no food and drink,
    /// nothing in <paramref name="excludedPoiIds"/>), ordered by the detour they add (half-kilometre steps) and then by the
    /// traveler's ranking. With a ranking orchestrator a place it leaves out (for example one removed recently) is never
    /// offered.
    /// </summary>
    internal static async Task<IReadOnlyList<PointOfInterest>> LoadRankedCorridorPlacesAsync(
        IApplicationDbContext dbContext,
        PoiRankingOrchestrator? rankingOrchestrator,
        long travelerUserId,
        HashSet<string> preferenceTokens,
        IReadOnlyList<RoutePoint> route,
        IReadOnlySet<long> excludedPoiIds,
        double corridorKm,
        int limit,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, int>? existingGroupCounts = null,
        DiversityCapOptions? diversityCaps = null,
        IReadOnlySet<string>? lovedCategories = null)
    {
        if (limit <= 0 || route.Count < 2)
        {
            return [];
        }

        var latitudeMargin = (decimal)(corridorKm / 110.574d);
        var middleLatitude = (double)route.Average(point => point.Latitude) * Math.PI / 180d;
        var longitudeMargin = (decimal)(corridorKm / (111.320d * Math.Max(0.1d, Math.Cos(middleLatitude))));
        var minimumLatitude = route.Min(point => point.Latitude) - latitudeMargin;
        var maximumLatitude = route.Max(point => point.Latitude) + latitudeMargin;
        var minimumLongitude = route.Min(point => point.Longitude) - longitudeMargin;
        var maximumLongitude = route.Max(point => point.Longitude) + longitudeMargin;
        var excluded = excludedPoiIds.ToArray();
        var pois = await dbContext.PointsOfInterest
            .WithPlanningIncludes()
            .Where(poi => poi.Status == PointOfInterestStatus.Active
                && poi.Latitude >= minimumLatitude
                && poi.Latitude <= maximumLatitude
                && poi.Longitude >= minimumLongitude
                && poi.Longitude <= maximumLongitude
                && !excluded.Contains(poi.Id))
            .ToListAsync(cancellationToken);
        var accommodationPoiIds = await PlanningPoiEligibility.AccommodationPoiIdsAsync(dbContext, cancellationToken);
        var alongRoute = pois
            .Where(PlanningPoiEligibility.IsPlanningReady)
            .Where(poi => PlanningPoiEligibility.IsAutoSchedulable(poi, accommodationPoiIds))
            .Where(poi => !PoiCategoryNames.IsFoodAndDrink(poi.Category?.Name))
            .Select(poi => (Poi: poi, Detour: CorridorDetourKm(route, new RoutePoint(poi.Latitude, poi.Longitude), corridorKm)))
            .Where(entry => entry.Detour.HasValue)
            .ToArray();
        if (alongRoute.Length == 0)
        {
            return [];
        }

        Func<PointOfInterest, decimal?> score;
        if (rankingOrchestrator is null)
        {
            score = poi => TravelerPreferenceScoring.CalculatePreferenceScore(poi, preferenceTokens);
        }
        else
        {
            // Distance is measured from the place itself: along the route every place is equally close.
            var ranking = await rankingOrchestrator.BuildRankingAsync(
                new PoiRankingInput(
                    travelerUserId,
                    preferenceTokens,
                    alongRoute
                        .Select(entry => PoiRankingInputCandidate.From(entry.Poi, entry.Poi.Latitude, entry.Poi.Longitude))
                        .ToArray()),
                cancellationToken);
            score = poi => ranking.Entries.TryGetValue(poi.Id, out var entry)
                ? entry.EffectiveDesirabilityScore
                : null;
        }

        // Least detour first, anywhere on the route: ordering by leg let a long first leg fill every slot with places
        // near the start. Detours within half a kilometre count as equal, so the traveler's ranking decides among them.
        var ordered = alongRoute
            .Select(entry => (entry.Poi, entry.Detour, Score: score(entry.Poi)))
            .Where(entry => entry.Score.HasValue)
            .OrderBy(entry => Math.Round(entry.Detour!.Value * 2d, MidpointRounding.AwayFromZero))
            .ThenByDescending(entry => entry.Score)
            .ThenBy(entry => entry.Poi.Id)
            .ToArray();

        if (diversityCaps is not null)
        {
            var counts = existingGroupCounts ?? EmptyGroupCounts;
            var loved = lovedCategories ?? EmptyLovedCategories;
            ordered = ordered
                .Where(entry => CanAddUnderDiversityCap(entry.Poi.Category?.Name, counts, diversityCaps, loved))
                .ToArray();
        }

        return DiversityStratifiedSelector
            .Select(ordered, limit, entry => entry.Poi.Category?.Name)
            .Select(entry => entry.Poi)
            .ToArray();
    }
}

public sealed record FillResult(
    IReadOnlyList<ItineraryStop> Stops,
    GeneratedItineraryPlan Plan,
    IReadOnlySet<long> AddedPoiIds,
    IReadOnlyList<long>? AddedOrder = null,
    IReadOnlyDictionary<long, int>? DetourMinutesByPoiId = null);