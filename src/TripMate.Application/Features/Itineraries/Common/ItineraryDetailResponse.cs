using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.Common;

public sealed record ItineraryDetailResponse(
    long ItineraryId,
    long SchedulingRequestId,
    string? Title,
    int Version,
    string Status,
    DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidTo,
    bool CanManage,
    decimal TotalEstimatedCost,
    int TotalDurationMinutes,
    IReadOnlyCollection<ItineraryDetailItemDto> Items,
    bool IsNavigationInProgress = false,
    TransportMode? TransportMode = null,
    ItineraryLocationDto? StartLocation = null,
    ItineraryLocationDto? EndLocation = null,
    decimal? BudgetVnd = null,
    SchedulingProvenanceDto? Provenance = null,
    ItineraryBoundaryLegDto? InitialLeg = null,
    ItineraryBoundaryLegDto? ReturnLeg = null,
    ItineraryOverflowDto? Overflow = null,
    long? TripId = null,
    int? DayNo = null,
    int? DayCount = null)
{
    public IReadOnlyList<GetDetail.ItineraryBookedServiceDto> BookedServices { get; init; } = [];
}

/// <summary>
/// UC-10 draft overflow (5.2): how the plan compares with the traveler's window, computed when read.
/// <paramref name="LateMinutes"/> is 0 when the plan returns in time; <paramref name="UnplacedPoiIds"/> are chosen places
/// that are not in the plan.
/// </summary>
public sealed record ItineraryOverflowDto(
    DateTimeOffset WindowEndUtc,
    DateTimeOffset? PlannedReturnUtc,
    int LateMinutes,
    IReadOnlyList<long> UnplacedPoiIds)
{
    public static ItineraryOverflowDto From(Itinerary itinerary, SchedulingRequest request)
    {
        var windowEnd = request.StartAtUtc.AddMinutes(request.AvailableMinutes);
        var plannedReturn = itinerary.ValidToUtc;
        var lateMinutes = LateMinutesOf(plannedReturn, windowEnd);
        var visitIds = itinerary.Items
            .Where(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId.HasValue)
            .Select(item => item.PointOfInterestId!.Value)
            .ToHashSet();
        var mandatoryIds = System.Text.Json.JsonSerializer.Deserialize<long[]>(request.MandatoryPoiIdsJson) ?? [];
        return new ItineraryOverflowDto(
            windowEnd,
            plannedReturn,
            lateMinutes,
            mandatoryIds.Where(id => !visitIds.Contains(id)).ToArray());
    }

    public static int LateMinutesOf(DateTimeOffset? plannedReturn, DateTimeOffset windowEnd) =>
        plannedReturn is { } end && end > windowEnd ? (int)Math.Ceiling((end - windowEnd).TotalMinutes) : 0;
}

public sealed record ItineraryBoundaryLegDto(
    int DurationMinutes,
    int? DistanceMeters,
    TransportMode TransportMode)
{
    public static ItineraryBoundaryLegDto? From(Itinerary.BoundaryLeg? leg, TransportMode transportMode) =>
        leg is { } value
            ? new ItineraryBoundaryLegDto(value.DurationMinutes, value.DistanceMeters, transportMode)
            : null;

    public static ItineraryBoundaryLegDto? FromGenerated(GeneratedBoundaryLeg? leg) =>
        leg is null
            ? null
            : new ItineraryBoundaryLegDto(leg.DurationMinutes, leg.DistanceMeters, leg.TransportMode);
}

internal static class ItineraryBoundaryLegExtensions
{
    public static void RecordBoundaryLegs(this Itinerary itinerary, GeneratedItineraryPlan plan) =>
        itinerary.RecordBoundaryLegs(plan.InitialLeg.ToDomainLeg(), plan.ReturnLeg.ToDomainLeg());

    public static Itinerary.BoundaryLeg? ToDomainLeg(this GeneratedBoundaryLeg? leg) =>
        leg is null ? null : new Itinerary.BoundaryLeg(leg.DurationMinutes, leg.DistanceMeters);
}

/// <summary>A start or end point of the trip. <c>Address</c> is null for a raw coordinate start.</summary>
public sealed record ItineraryLocationDto(decimal Latitude, decimal Longitude, string? Address, string? Name = null);

public sealed record ItineraryDetailItemDto(
    long ItemId,
    int SequenceNo,
    long? PoiId,
    string? PoiName,
    string? Category,
    ItineraryItemKind Kind,
    DateTimeOffset PlannedArrival,
    DateTimeOffset PlannedDeparture,
    int? TravelDurationFromPreviousMinutes,
    int StayDurationMinutes,
    decimal? EstimatedCost,
    bool IsMandatory,
    string? RecommendationReason,
    string? FriendlyExplanation,
    bool IsUnavailable,
    decimal? Latitude,
    decimal? Longitude,
    CostKind CostKind,
    int? TravelDistanceFromPreviousMeters,
    TransportMode? TransportModeFromPrevious,
    string? Address,
    bool IsDurationCompressed = false,
    bool IsStayCustom = false,
    bool AddedByFill = false,
    string? ThumbnailUrl = null);

public sealed record ItineraryAccess(
    ItineraryDetailAccessKind AccessKind,
    long RequestedItineraryId,
    long SchedulingRequestId,
    Itinerary CurrentItinerary,
    bool CanManage);

public enum ItineraryDetailAccessKind
{
    Owner = 1,
    GroupMember = 2,
}