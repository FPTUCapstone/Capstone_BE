using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.Common;

/// <summary>Stable, non-blocking itinerary warning codes (spec: warnings never block a Draft save).</summary>
public static class TourItineraryWarningCodes
{
    public const string DuplicatePoi = "duplicate_poi";
    public const string PoiClosedOnDay = "poi_closed_on_day";
    public const string OutsideOpeningHours = "outside_opening_hours";
    public const string OpeningHoursUnknown = "opening_hours_unknown";
    public const string InsufficientTravelTime = "insufficient_travel_time";
    public const string TravelTimeUnreachable = "travel_time_unreachable";
    public const string TravelTimeUnverifiable = "travel_time_unverifiable";
}

public static class TourWarningDurationSources
{
    public const string Catalog = "Catalog";
    public const string Mapbox = "Mapbox";
    public const string SameLocation = "SameLocation";
}

public static class TourWarningReasons
{
    public const string MissingPlannedTime = "missing_planned_time";
    public const string MissingTransportMode = "missing_transport_mode";
    public const string MissingPoiCoordinates = "missing_poi_coordinates";
    public const string PublicTransitRouteUnavailable = "public_transit_route_unavailable";
    public const string RouteProviderUnavailable = "route_provider_unavailable";
}

public sealed record OperatorTourWarningDto(string Code, int? DayNo, int? SequenceNo, long? PoiId)
{
    public int? TargetSequenceNo { get; init; }

    public long? TargetPoiId { get; init; }

    public string? FromPoiName { get; init; }

    public string? ToPoiName { get; init; }

    public string? TransportMode { get; init; }

    public int? RequiredTravelMinutes { get; init; }

    public long? AvailableMinutes { get; init; }

    public long? ShortfallMinutes { get; init; }

    public string? DurationSource { get; init; }

    public string? Reason { get; init; }
}

public sealed record TourItineraryItemFact(
    int DayNo,
    int SequenceNo,
    long PoiId,
    TimeOnly? PlannedTime,
    int StayDurationMinutes,
    TransportMode? TransportModeToNext = null,
    string? PoiName = null);

/// <param name="DayOfWeek">0 = Sunday ... 6 = Saturday, as stored in <c>PoiOpeningHours</c>.</param>
public sealed record PoiOpeningHoursFact(long PoiId, byte DayOfWeek, TimeOnly? OpenTime, TimeOnly? CloseTime, bool IsClosed);

public readonly record struct TourLegKey(int DayNo, int FromSequenceNo, int ToSequenceNo);

public enum TourLegResolutionStatus
{
    Resolved = 1,
    Unreachable = 2,
    Unverifiable = 3,
}

public sealed record TourLegTravelResolution(
    TourLegResolutionStatus Status,
    int? RequiredTravelMinutes = null,
    string? DurationSource = null,
    string? Reason = null);

public sealed record TourItineraryLegDto(
    int DayNo,
    int FromSequenceNo,
    int ToSequenceNo,
    long FromPoiId,
    long ToPoiId,
    string? FromPoiName,
    string? ToPoiName,
    string? TransportMode,
    string Status,
    int? TravelMinutes,
    long? AvailableMinutes,
    long? IdleMinutes,
    string? DurationSource,
    string? Reason);

/// <summary>
/// Pure evaluation of itinerary feasibility warnings. Only the facts the system actually holds are
/// judged: missing opening-hours or routing data yields an explicit unknown/unverifiable warning,
/// never a fabricated estimate.
/// </summary>
public static class TourItineraryWarningEvaluator
{
    public static IReadOnlyList<OperatorTourWarningDto> Evaluate(
        IReadOnlyList<TourItineraryItemFact> items,
        DateOnly? firstDepartureLocalDate,
        IReadOnlyList<PoiOpeningHoursFact> openingHours) =>
        Evaluate(items, firstDepartureLocalDate, openingHours, tourTransportMode: null, legDurations: null);

    public static IReadOnlyList<OperatorTourWarningDto> Evaluate(
        IReadOnlyList<TourItineraryItemFact> items,
        DateOnly? firstDepartureLocalDate,
        IReadOnlyList<PoiOpeningHoursFact> openingHours,
        TransportMode? tourTransportMode,
        IReadOnlyDictionary<TourLegKey, TourLegTravelResolution>? legDurations)
    {
        var warnings = new List<OperatorTourWarningDto>();
        var ordered = items.OrderBy(item => item.DayNo).ThenBy(item => item.SequenceNo).ToList();

        foreach (var group in ordered.GroupBy(item => item.PoiId).Where(group => group.Count() > 1))
        {
            // Report each repeat after the first so the operator can find the duplicate stop.
            foreach (var repeat in group.Skip(1))
            {
                warnings.Add(new OperatorTourWarningDto(
                    TourItineraryWarningCodes.DuplicatePoi, repeat.DayNo, repeat.SequenceNo, repeat.PoiId));
            }
        }

        if (firstDepartureLocalDate is not null)
        {
            foreach (var item in ordered.Where(item => item.PlannedTime.HasValue))
            {
                long dayNumber = (long)firstDepartureLocalDate.Value.DayNumber + item.DayNo - 1;
                if (dayNumber < DateOnly.MinValue.DayNumber || dayNumber > DateOnly.MaxValue.DayNumber)
                {
                    warnings.Add(new OperatorTourWarningDto(
                        TourItineraryWarningCodes.OpeningHoursUnknown, item.DayNo, item.SequenceNo, item.PoiId));
                    continue;
                }
                var date = DateOnly.FromDayNumber((int)dayNumber);
                byte dayOfWeek = (byte)date.DayOfWeek;
                var hours = openingHours.FirstOrDefault(candidate =>
                    candidate.PoiId == item.PoiId && candidate.DayOfWeek == dayOfWeek);
                if (hours is null)
                {
                    warnings.Add(new OperatorTourWarningDto(
                        TourItineraryWarningCodes.OpeningHoursUnknown, item.DayNo, item.SequenceNo, item.PoiId));
                    continue;
                }

                if (hours.IsClosed)
                {
                    warnings.Add(new OperatorTourWarningDto(
                        TourItineraryWarningCodes.PoiClosedOnDay, item.DayNo, item.SequenceNo, item.PoiId));
                    continue;
                }

                var start = item.PlannedTime!.Value.ToTimeSpan();
                var end = start + TimeSpan.FromMinutes(item.StayDurationMinutes);
                if (hours.OpenTime is null || hours.CloseTime is null) continue;
                if (start < hours.OpenTime.Value.ToTimeSpan() || end > hours.CloseTime.Value.ToTimeSpan())
                {
                    warnings.Add(new OperatorTourWarningDto(
                        TourItineraryWarningCodes.OutsideOpeningHours, item.DayNo, item.SequenceNo, item.PoiId));
                }
            }
        }

        EvaluateSameDayTravelLegs(ordered, tourTransportMode, legDurations, warnings);
        return warnings;
    }

    private static void EvaluateSameDayTravelLegs(
        IReadOnlyList<TourItineraryItemFact> ordered,
        TransportMode? tourTransportMode,
        IReadOnlyDictionary<TourLegKey, TourLegTravelResolution>? legDurations,
        List<OperatorTourWarningDto> warnings)
    {
        if (legDurations is null && !tourTransportMode.HasValue && ordered.All(item => !item.TransportModeToNext.HasValue))
        {
            // Preserve opening-hours-only callers; the warning service passes a non-null leg dictionary.
            return;
        }

        for (int index = 0; index < ordered.Count - 1; index++)
        {
            var current = ordered[index];
            var next = ordered[index + 1];
            if (current.DayNo != next.DayNo)
            {
                // Multi-day transition (day D -> day D+1) is excluded unless explicit overnight rules exist.
                continue;
            }

            TransportMode? effectiveMode = current.TransportModeToNext ?? tourTransportMode;
            string? modeName = effectiveMode?.ToString();

            if (!current.PlannedTime.HasValue || !next.PlannedTime.HasValue)
            {
                warnings.Add(new OperatorTourWarningDto(
                    TourItineraryWarningCodes.TravelTimeUnverifiable,
                    current.DayNo,
                    current.SequenceNo,
                    current.PoiId)
                {
                    TargetSequenceNo = next.SequenceNo,
                    TargetPoiId = next.PoiId,
                    FromPoiName = current.PoiName,
                    ToPoiName = next.PoiName,
                    TransportMode = modeName,
                    Reason = TourWarningReasons.MissingPlannedTime,
                });
                continue;
            }

            TimeSpan currentEnd = current.PlannedTime.Value.ToTimeSpan()
                + TimeSpan.FromMinutes(current.StayDurationMinutes);
            TimeSpan availableSpan = next.PlannedTime.Value.ToTimeSpan() - currentEnd;
            long availableMinutes = (long)Math.Floor(availableSpan.TotalMinutes);

            if (!effectiveMode.HasValue)
            {
                warnings.Add(new OperatorTourWarningDto(
                    TourItineraryWarningCodes.TravelTimeUnverifiable,
                    current.DayNo,
                    current.SequenceNo,
                    current.PoiId)
                {
                    TargetSequenceNo = next.SequenceNo,
                    TargetPoiId = next.PoiId,
                    FromPoiName = current.PoiName,
                    ToPoiName = next.PoiName,
                    AvailableMinutes = availableMinutes,
                    Reason = TourWarningReasons.MissingTransportMode,
                });
                continue;
            }

            var key = new TourLegKey(current.DayNo, current.SequenceNo, next.SequenceNo);
            if (legDurations is null || !legDurations.TryGetValue(key, out var resolution))
            {
                warnings.Add(new OperatorTourWarningDto(
                    TourItineraryWarningCodes.TravelTimeUnverifiable,
                    current.DayNo,
                    current.SequenceNo,
                    current.PoiId)
                {
                    TargetSequenceNo = next.SequenceNo,
                    TargetPoiId = next.PoiId,
                    FromPoiName = current.PoiName,
                    ToPoiName = next.PoiName,
                    TransportMode = modeName,
                    AvailableMinutes = availableMinutes,
                    Reason = TourWarningReasons.RouteProviderUnavailable,
                });
                continue;
            }

            switch (resolution.Status)
            {
                case TourLegResolutionStatus.Unreachable:
                    warnings.Add(new OperatorTourWarningDto(
                        TourItineraryWarningCodes.TravelTimeUnreachable,
                        current.DayNo,
                        current.SequenceNo,
                        current.PoiId)
                    {
                        TargetSequenceNo = next.SequenceNo,
                        TargetPoiId = next.PoiId,
                        FromPoiName = current.PoiName,
                        ToPoiName = next.PoiName,
                        TransportMode = modeName,
                        AvailableMinutes = availableMinutes,
                        DurationSource = resolution.DurationSource,
                    });
                    break;

                case TourLegResolutionStatus.Unverifiable:
                    warnings.Add(new OperatorTourWarningDto(
                        TourItineraryWarningCodes.TravelTimeUnverifiable,
                        current.DayNo,
                        current.SequenceNo,
                        current.PoiId)
                    {
                        TargetSequenceNo = next.SequenceNo,
                        TargetPoiId = next.PoiId,
                        FromPoiName = current.PoiName,
                        ToPoiName = next.PoiName,
                        TransportMode = modeName,
                        AvailableMinutes = availableMinutes,
                        DurationSource = resolution.DurationSource,
                        Reason = resolution.Reason ?? TourWarningReasons.RouteProviderUnavailable,
                    });
                    break;

                case TourLegResolutionStatus.Resolved:
                    int required = resolution.RequiredTravelMinutes!.Value;
                    if (availableMinutes < required)
                    {
                        warnings.Add(new OperatorTourWarningDto(
                            TourItineraryWarningCodes.InsufficientTravelTime,
                            current.DayNo,
                            current.SequenceNo,
                            current.PoiId)
                        {
                            TargetSequenceNo = next.SequenceNo,
                            TargetPoiId = next.PoiId,
                            FromPoiName = current.PoiName,
                            ToPoiName = next.PoiName,
                            TransportMode = modeName,
                            RequiredTravelMinutes = required,
                            AvailableMinutes = availableMinutes,
                            ShortfallMinutes = required - availableMinutes,
                            DurationSource = resolution.DurationSource,
                        });
                    }
                    break;
            }
        }
    }

    public static IReadOnlyList<TourItineraryLegDto> BuildSameDayLegs(
        IReadOnlyList<TourItineraryItemFact> items,
        TransportMode? tourTransportMode,
        IReadOnlyDictionary<TourLegKey, TourLegTravelResolution>? legDurations)
    {
        var legs = new List<TourItineraryLegDto>();
        var ordered = items.OrderBy(item => item.DayNo).ThenBy(item => item.SequenceNo).ToList();

        for (int index = 0; index < ordered.Count - 1; index++)
        {
            var current = ordered[index];
            var next = ordered[index + 1];
            if (current.DayNo != next.DayNo)
            {
                continue;
            }

            TransportMode? effectiveMode = current.TransportModeToNext ?? tourTransportMode;
            string? modeName = effectiveMode?.ToString();

            if (!current.PlannedTime.HasValue || !next.PlannedTime.HasValue)
            {
                legs.Add(new TourItineraryLegDto(
                    current.DayNo,
                    current.SequenceNo,
                    next.SequenceNo,
                    current.PoiId,
                    next.PoiId,
                    current.PoiName,
                    next.PoiName,
                    modeName,
                    nameof(TourLegResolutionStatus.Unverifiable),
                    TravelMinutes: null,
                    AvailableMinutes: null,
                    IdleMinutes: null,
                    DurationSource: null,
                    Reason: TourWarningReasons.MissingPlannedTime));
                continue;
            }

            TimeSpan currentEnd = current.PlannedTime.Value.ToTimeSpan()
                + TimeSpan.FromMinutes(current.StayDurationMinutes);
            long availableMinutes = (long)Math.Floor((next.PlannedTime.Value.ToTimeSpan() - currentEnd).TotalMinutes);

            if (!effectiveMode.HasValue)
            {
                legs.Add(new TourItineraryLegDto(
                    current.DayNo,
                    current.SequenceNo,
                    next.SequenceNo,
                    current.PoiId,
                    next.PoiId,
                    current.PoiName,
                    next.PoiName,
                    TransportMode: null,
                    nameof(TourLegResolutionStatus.Unverifiable),
                    TravelMinutes: null,
                    AvailableMinutes: availableMinutes,
                    IdleMinutes: null,
                    DurationSource: null,
                    Reason: TourWarningReasons.MissingTransportMode));
                continue;
            }

            var key = new TourLegKey(current.DayNo, current.SequenceNo, next.SequenceNo);
            if (legDurations is null || !legDurations.TryGetValue(key, out var resolution))
            {
                legs.Add(new TourItineraryLegDto(
                    current.DayNo,
                    current.SequenceNo,
                    next.SequenceNo,
                    current.PoiId,
                    next.PoiId,
                    current.PoiName,
                    next.PoiName,
                    modeName,
                    nameof(TourLegResolutionStatus.Unverifiable),
                    TravelMinutes: null,
                    AvailableMinutes: availableMinutes,
                    IdleMinutes: null,
                    DurationSource: null,
                    Reason: TourWarningReasons.RouteProviderUnavailable));
                continue;
            }

            switch (resolution.Status)
            {
                case TourLegResolutionStatus.Resolved:
                    int? travelMinutes = resolution.RequiredTravelMinutes;
                    long? idleMinutes = travelMinutes.HasValue
                        ? Math.Max(0, availableMinutes - travelMinutes.Value)
                        : null;
                    legs.Add(new TourItineraryLegDto(
                        current.DayNo,
                        current.SequenceNo,
                        next.SequenceNo,
                        current.PoiId,
                        next.PoiId,
                        current.PoiName,
                        next.PoiName,
                        modeName,
                        nameof(TourLegResolutionStatus.Resolved),
                        TravelMinutes: travelMinutes,
                        AvailableMinutes: availableMinutes,
                        IdleMinutes: idleMinutes,
                        DurationSource: resolution.DurationSource,
                        Reason: null));
                    break;

                case TourLegResolutionStatus.Unreachable:
                    legs.Add(new TourItineraryLegDto(
                        current.DayNo,
                        current.SequenceNo,
                        next.SequenceNo,
                        current.PoiId,
                        next.PoiId,
                        current.PoiName,
                        next.PoiName,
                        modeName,
                        nameof(TourLegResolutionStatus.Unreachable),
                        TravelMinutes: null,
                        AvailableMinutes: availableMinutes,
                        IdleMinutes: null,
                        DurationSource: resolution.DurationSource,
                        Reason: null));
                    break;

                default:
                    legs.Add(new TourItineraryLegDto(
                        current.DayNo,
                        current.SequenceNo,
                        next.SequenceNo,
                        current.PoiId,
                        next.PoiId,
                        current.PoiName,
                        next.PoiName,
                        modeName,
                        nameof(TourLegResolutionStatus.Unverifiable),
                        TravelMinutes: null,
                        AvailableMinutes: availableMinutes,
                        IdleMinutes: null,
                        DurationSource: resolution.DurationSource,
                        Reason: resolution.Reason ?? TourWarningReasons.RouteProviderUnavailable));
                    break;
            }
        }

        return legs;
    }
}