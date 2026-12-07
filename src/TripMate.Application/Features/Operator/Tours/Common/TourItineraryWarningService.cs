using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.Common;

public sealed record TourItineraryEvaluationResult(
    IReadOnlyList<OperatorTourWarningDto> Warnings,
    IReadOnlyList<TourItineraryLegDto> Legs);

public sealed class TourItineraryWarningService(
    IApplicationDbContext dbContext,
    IRouteDurationProvider? routeDurationProvider = null,
    ITourRouteDurationCache? routeDurationCache = null,
    ILogger<TourItineraryWarningService>? logger = null)
{
    public const int MaxPointsPerProviderBatch = 25;
    public const int MaxProviderCallsPerEvaluation = 4;

    private readonly ITourRouteDurationCache _cache = routeDurationCache ?? NullTourRouteDurationCache.Instance;

    public static DateOnly? ResolveFirstDepartureLocalDate(
        IEnumerable<(string Status, DateTimeOffset StartAtUtc)> departures,
        string? timeZoneId)
    {
        var firstScheduled = departures
            .Where(departure => string.Equals(departure.Status, nameof(TourScheduleStatus.Scheduled), StringComparison.Ordinal))
            .OrderBy(departure => departure.StartAtUtc)
            .FirstOrDefault();
        if (firstScheduled == default)
        {
            return null;
        }

        string effectiveTimeZone = string.IsNullOrWhiteSpace(timeZoneId)
            ? Tour.DefaultTimeZoneId
            : timeZoneId.Trim();
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(effectiveTimeZone, out var zone))
        {
            return null;
        }

        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(firstScheduled.StartAtUtc, zone).DateTime);
    }

    public async Task<IReadOnlyList<OperatorTourWarningDto>> EvaluateForTourIdAsync(
        long tourId,
        CancellationToken cancellationToken)
    {
        var tour = await dbContext.Tours.AsNoTracking()
            .Where(candidate => candidate.Id == tourId)
            .Select(candidate => new
            {
                candidate.TimeZoneId,
                candidate.TransportMode,
                Items = candidate.ItineraryItems
                    .OrderBy(item => item.DayNo)
                    .ThenBy(item => item.SequenceNo)
                    .Select(item => new TourItineraryItemFact(
                        item.DayNo,
                        item.SequenceNo,
                        item.PoiId,
                        item.PlannedTime,
                        item.StayDurationMinutes,
                        item.TransportModeToNext,
                        item.Poi.Name))
                    .ToList(),
                Departures = candidate.Schedules
                    .Select(schedule => new { Status = schedule.Status.ToString(), schedule.StartAtUtc })
                    .ToList(),
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (tour is null)
        {
            return [];
        }

        var firstLocalDate = ResolveFirstDepartureLocalDate(
            tour.Departures.Select(departure => (departure.Status, departure.StartAtUtc)),
            tour.TimeZoneId);

        return await EvaluateAsync(tour.Items, firstLocalDate, tour.TransportMode, cancellationToken);
    }

    public async Task<IReadOnlyList<OperatorTourWarningDto>> EvaluateAsync(
        IReadOnlyList<TourItineraryItemFact> items,
        DateOnly? firstDepartureLocalDate,
        TransportMode? tourTransportMode,
        CancellationToken cancellationToken) =>
        (await EvaluateWithLegsAsync(items, firstDepartureLocalDate, tourTransportMode, cancellationToken)).Warnings;

    public async Task<TourItineraryEvaluationResult> EvaluateWithLegsAsync(
        IReadOnlyList<TourItineraryItemFact> items,
        DateOnly? firstDepartureLocalDate,
        TransportMode? tourTransportMode,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return new TourItineraryEvaluationResult([], []);
        }

        long[] poiIds = items.Select(item => item.PoiId).Distinct().ToArray();

        var openingHours = await dbContext.PoiOpeningHours.AsNoTracking()
            .Where(candidate => poiIds.Contains(candidate.PointOfInterestId))
            .Select(candidate => new PoiOpeningHoursFact(
                candidate.PointOfInterestId, candidate.DayOfWeek, candidate.OpenTime, candidate.CloseTime, candidate.IsClosed))
            .ToListAsync(cancellationToken);

        var poisById = await dbContext.PointsOfInterest.AsNoTracking()
            .Where(poi => poiIds.Contains(poi.Id))
            .Select(poi => new PoiFact(poi.Id, poi.Name, poi.Latitude, poi.Longitude, poi.Status))
            .ToDictionaryAsync(poi => poi.Id, cancellationToken);

        var ordered = items
            .Select(item =>
            {
                string? poiName = poisById.TryGetValue(item.PoiId, out var poi) && !string.IsNullOrWhiteSpace(poi.Name)
                    ? poi.Name
                    : item.PoiName;
                return item with { PoiName = poiName };
            })
            .OrderBy(item => item.DayNo)
            .ThenBy(item => item.SequenceNo)
            .ToList();

        var legResolutions = await ResolveLegDurationsAsync(ordered, tourTransportMode, poisById, poiIds, cancellationToken);

        var warnings = TourItineraryWarningEvaluator.Evaluate(
            ordered,
            firstDepartureLocalDate,
            openingHours,
            tourTransportMode,
            legResolutions);
        var legs = TourItineraryWarningEvaluator.BuildSameDayLegs(
            ordered,
            tourTransportMode,
            legResolutions);

        return new TourItineraryEvaluationResult(warnings, legs);
    }

    private async Task<Dictionary<TourLegKey, TourLegTravelResolution>> ResolveLegDurationsAsync(
        IReadOnlyList<TourItineraryItemFact> ordered,
        TransportMode? tourTransportMode,
        IReadOnlyDictionary<long, PoiFact> poisById,
        long[] poiIds,
        CancellationToken cancellationToken)
    {
        var resolutions = new Dictionary<TourLegKey, TourLegTravelResolution>();
        var candidateLegs = new List<CandidateLeg>();

        for (int index = 0; index < ordered.Count - 1; index++)
        {
            var current = ordered[index];
            var next = ordered[index + 1];
            if (current.DayNo != next.DayNo)
            {
                continue;
            }

            if (!current.PlannedTime.HasValue || !next.PlannedTime.HasValue)
            {
                continue;
            }

            var effectiveMode = current.TransportModeToNext ?? tourTransportMode;
            if (!effectiveMode.HasValue)
            {
                continue;
            }

            candidateLegs.Add(new CandidateLeg(
                new TourLegKey(current.DayNo, current.SequenceNo, next.SequenceNo),
                current.PoiId,
                next.PoiId,
                effectiveMode.Value));
        }

        if (candidateLegs.Count == 0)
        {
            return resolutions;
        }

        var neededModes = candidateLegs.Select(leg => leg.Mode).Distinct().ToArray();
        var catalogSegments = await dbContext.RouteSegments.AsNoTracking()
            .Where(segment => segment.Status == RouteStatus.Active
                && neededModes.Contains(segment.TransportMode)
                && segment.FromPoi.Status == PointOfInterestStatus.Active
                && segment.ToPoi.Status == PointOfInterestStatus.Active
                && poiIds.Contains(segment.FromPoiId)
                && poiIds.Contains(segment.ToPoiId))
            .Select(segment => new
            {
                segment.FromPoiId,
                segment.ToPoiId,
                segment.TransportMode,
                segment.EstimatedDurationMinutes,
            })
            .ToListAsync(cancellationToken);

        var catalogEdges = catalogSegments
            .GroupBy(segment => (segment.FromPoiId, segment.ToPoiId, segment.TransportMode))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().EstimatedDurationMinutes);

        var providerMisses = new List<ProviderLegMiss>();

        foreach (var leg in candidateLegs)
        {
            if (catalogEdges.TryGetValue((leg.FromPoiId, leg.ToPoiId, leg.Mode), out int catalogMinutes))
            {
                resolutions[leg.Key] = new TourLegTravelResolution(
                    TourLegResolutionStatus.Resolved,
                    catalogMinutes,
                    TourWarningDurationSources.Catalog);
                continue;
            }

            if (!poisById.TryGetValue(leg.FromPoiId, out var fromPoi)
                || !poisById.TryGetValue(leg.ToPoiId, out var toPoi)
                || fromPoi.Status != PointOfInterestStatus.Active
                || toPoi.Status != PointOfInterestStatus.Active)
            {
                resolutions[leg.Key] = new TourLegTravelResolution(
                    TourLegResolutionStatus.Unverifiable,
                    Reason: TourWarningReasons.MissingPoiCoordinates);
                continue;
            }

            if (fromPoi.Id == toPoi.Id)
            {
                resolutions[leg.Key] = new TourLegTravelResolution(
                    TourLegResolutionStatus.Resolved,
                    0,
                    TourWarningDurationSources.SameLocation);
                continue;
            }

            if (!HasUsableCoordinates(fromPoi.Latitude, fromPoi.Longitude)
                || !HasUsableCoordinates(toPoi.Latitude, toPoi.Longitude))
            {
                resolutions[leg.Key] = new TourLegTravelResolution(
                    TourLegResolutionStatus.Unverifiable,
                    Reason: TourWarningReasons.MissingPoiCoordinates);
                continue;
            }

            if (fromPoi.Latitude == toPoi.Latitude && fromPoi.Longitude == toPoi.Longitude)
            {
                resolutions[leg.Key] = new TourLegTravelResolution(
                    TourLegResolutionStatus.Resolved,
                    0,
                    TourWarningDurationSources.SameLocation);
                continue;
            }

            if (leg.Mode == TransportMode.PublicTransit)
            {
                resolutions[leg.Key] = new TourLegTravelResolution(
                    TourLegResolutionStatus.Unverifiable,
                    Reason: TourWarningReasons.PublicTransitRouteUnavailable);
                continue;
            }

            var cacheKey = new TourRouteDurationCacheKey(
                fromPoi.Id,
                Round6(fromPoi.Latitude),
                Round6(fromPoi.Longitude),
                toPoi.Id,
                Round6(toPoi.Latitude),
                Round6(toPoi.Longitude),
                leg.Mode);

            if (_cache.TryGet(cacheKey, out var cached))
            {
                resolutions[leg.Key] = cached.IsReachable
                    ? new TourLegTravelResolution(
                        TourLegResolutionStatus.Resolved,
                        cached.DurationMinutes,
                        TourWarningDurationSources.Mapbox)
                    : new TourLegTravelResolution(
                        TourLegResolutionStatus.Unreachable,
                        DurationSource: TourWarningDurationSources.Mapbox);
                continue;
            }

            providerMisses.Add(new ProviderLegMiss(
                leg.Key,
                leg.Mode,
                new RoutePoint(fromPoi.Latitude, fromPoi.Longitude, fromPoi.Id),
                new RoutePoint(toPoi.Latitude, toPoi.Longitude, toPoi.Id),
                cacheKey));
        }

        if (providerMisses.Count > 0)
        {
            await ResolveProviderMissesAsync(providerMisses, resolutions, cancellationToken);
        }

        return resolutions;
    }

    private async Task ResolveProviderMissesAsync(
        IReadOnlyList<ProviderLegMiss> misses,
        Dictionary<TourLegKey, TourLegTravelResolution> resolutions,
        CancellationToken cancellationToken)
    {
        if (routeDurationProvider is null)
        {
            foreach (var miss in misses)
            {
                resolutions[miss.Key] = new TourLegTravelResolution(
                    TourLegResolutionStatus.Unverifiable,
                    Reason: TourWarningReasons.RouteProviderUnavailable);
            }
            return;
        }

        int callsUsed = 0;
        foreach (var modeGroup in misses.GroupBy(miss => miss.Mode))
        {
            if (!routeDurationProvider.SupportsTransportMode(modeGroup.Key))
            {
                foreach (var miss in modeGroup)
                {
                    resolutions[miss.Key] = new TourLegTravelResolution(
                        TourLegResolutionStatus.Unverifiable,
                        Reason: TourWarningReasons.RouteProviderUnavailable);
                }
                continue;
            }

            foreach (var batch in PartitionByPointLimit(modeGroup.ToList(), MaxPointsPerProviderBatch))
            {
                if (callsUsed >= MaxProviderCallsPerEvaluation)
                {
                    foreach (var miss in batch.Legs)
                    {
                        resolutions[miss.Key] = new TourLegTravelResolution(
                            TourLegResolutionStatus.Unverifiable,
                            Reason: TourWarningReasons.RouteProviderUnavailable);
                    }
                    continue;
                }

                callsUsed++;
                try
                {
                    var matrix = await routeDurationProvider.GetMatrixAsync(
                        batch.Points, modeGroup.Key, cancellationToken);
                    if (matrix is null || matrix.PointCount != batch.Points.Count)
                    {
                        throw new InvalidOperationException("The route duration matrix does not match the requested points.");
                    }

                    foreach (var miss in batch.Legs)
                    {
                        int fromIdx = batch.PointIndexByPoint[miss.From];
                        int toIdx = batch.PointIndexByPoint[miss.To];
                        if (!matrix.IsReachable(fromIdx, toIdx))
                        {
                            _cache.Set(miss.CacheKey, new CachedTourRouteDuration(false, 0));
                            resolutions[miss.Key] = new TourLegTravelResolution(
                                TourLegResolutionStatus.Unreachable,
                                DurationSource: TourWarningDurationSources.Mapbox);
                        }
                        else
                        {
                            int minutes = matrix.GetMinutes(fromIdx, toIdx);
                            _cache.Set(miss.CacheKey, new CachedTourRouteDuration(true, minutes));
                            resolutions[miss.Key] = new TourLegTravelResolution(
                                TourLegResolutionStatus.Resolved,
                                minutes,
                                TourWarningDurationSources.Mapbox);
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is RouteDurationProviderException
                    or OperationCanceledException
                    or TimeoutException
                    or HttpRequestException
                    or InvalidOperationException
                    or NotSupportedException)
                {
                    logger?.LogWarning(
                        ex,
                        "Route duration lookup failed while evaluating tour itinerary warnings for mode {TransportMode}.",
                        modeGroup.Key);

                    foreach (var miss in batch.Legs)
                    {
                        resolutions[miss.Key] = new TourLegTravelResolution(
                            TourLegResolutionStatus.Unverifiable,
                            Reason: TourWarningReasons.RouteProviderUnavailable);
                    }
                }
            }
        }
    }

    private static IEnumerable<ProviderBatch> PartitionByPointLimit(
        IReadOnlyList<ProviderLegMiss> misses,
        int maxPoints)
    {
        var points = new List<RoutePoint>();
        var indexByPoint = new Dictionary<RoutePoint, int>();
        var legs = new List<ProviderLegMiss>();

        foreach (var miss in misses)
        {
            int needed = 0;
            if (!indexByPoint.ContainsKey(miss.From)) needed++;
            if (miss.To != miss.From && !indexByPoint.ContainsKey(miss.To)) needed++;

            if (legs.Count > 0 && points.Count + needed > maxPoints)
            {
                yield return new ProviderBatch(points, indexByPoint, legs);
                points = [];
                indexByPoint = [];
                legs = [];
            }

            if (!indexByPoint.TryGetValue(miss.From, out _))
            {
                indexByPoint[miss.From] = points.Count;
                points.Add(miss.From);
            }

            if (!indexByPoint.TryGetValue(miss.To, out _))
            {
                indexByPoint[miss.To] = points.Count;
                points.Add(miss.To);
            }

            legs.Add(miss);
        }

        if (legs.Count > 0)
        {
            yield return new ProviderBatch(points, indexByPoint, legs);
        }
    }

    private static bool HasUsableCoordinates(decimal latitude, decimal longitude) =>
        latitude is >= -90m and <= 90m
        && longitude is >= -180m and <= 180m
        && !(latitude == 0m && longitude == 0m);

    private static decimal Round6(decimal value) => decimal.Round(value, 6, MidpointRounding.AwayFromZero);

    private sealed record PoiFact(long Id, string Name, decimal Latitude, decimal Longitude, PointOfInterestStatus Status);

    private sealed record CandidateLeg(TourLegKey Key, long FromPoiId, long ToPoiId, TransportMode Mode);

    private sealed record ProviderLegMiss(
        TourLegKey Key,
        TransportMode Mode,
        RoutePoint From,
        RoutePoint To,
        TourRouteDurationCacheKey CacheKey);

    private sealed record ProviderBatch(
        IReadOnlyList<RoutePoint> Points,
        IReadOnlyDictionary<RoutePoint, int> PointIndexByPoint,
        IReadOnlyList<ProviderLegMiss> Legs);
}