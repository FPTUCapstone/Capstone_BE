using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Common;

public sealed record GenerationOpeningHours(byte DayOfWeek, TimeOnly OpenTime, TimeOnly CloseTime);

public sealed record GenerationCandidate(
    long Id,
    string Name,
    RoutePoint Location,
    int VisitDurationMinutes,
    decimal? EstimatedVisitCost,
    IReadOnlyCollection<GenerationOpeningHours> OpeningHours,
    decimal? TripMateBaseScore = null,
    decimal? EffectiveDesirabilityScore = null,
    decimal? ScenicScoreForRanking = null,
    decimal? PhotoRatingForRanking = null,
    decimal? EstimatedVisitCostForRanking = null,
    int PreferenceScore = 0,
    decimal? ScenicScore = null,
    decimal? PhotoRating = null,
    string? CategoryName = null,
    bool HasShelter = false,
    IndoorOutdoorType IndoorOutdoor = IndoorOutdoorType.Outdoor,
    IReadOnlyCollection<string>? Tags = null,
    IReadOnlyCollection<GenerationOpeningBreak>? OpeningBreaks = null,
    IReadOnlyCollection<GenerationOpeningException>? OpeningExceptions = null);

public sealed record GenerationInput(
    DateTimeOffset StartAtUtc,
    TimeZoneInfo TimeZone,
    RoutePoint Start,
    RoutePoint End,
    int AvailableMinutes,
    TransportMode TransportMode,
    RestPreference RestPreference,
    decimal? BudgetVnd,
    IReadOnlyCollection<GenerationCandidate> Candidates,
    IReadOnlyCollection<long> MandatoryPoiIds,
    IReadOnlySet<string>? LovedCategories = null,
    bool LunchBreak = false,
    long? PrimaryPoiId = null);

public sealed record GeneratedItineraryItem(
    int SequenceNo,
    long? PointOfInterestId,
    string? PointOfInterestName,
    ItineraryItemKind Kind,
    DateTimeOffset PlannedArrivalUtc,
    DateTimeOffset PlannedDepartureUtc,
    bool IsMandatory,
    decimal? EstimatedCost,
    string RecommendationReason,
    int? TravelDurationToNextMinutes = null,
    int? TravelDistanceToNextMeters = null,
    TransportMode? TransportModeToNext = null,
    bool IsStayCustom = false,
    bool AddedByFill = false);

public sealed record GeneratedBoundaryLeg(
    int DurationMinutes,
    int? DistanceMeters,
    TransportMode TransportMode);

public sealed record GeneratedItineraryPlan(
    IReadOnlyCollection<GeneratedItineraryItem> Items,
    DateTimeOffset EndAtUtc,
    int TotalDurationMinutes,
    decimal TotalEstimatedCost,
    long? ModelObjective = null,
    SchedulingProvenance? Provenance = null,
    GeneratedBoundaryLeg? InitialLeg = null,
    GeneratedBoundaryLeg? ReturnLeg = null);