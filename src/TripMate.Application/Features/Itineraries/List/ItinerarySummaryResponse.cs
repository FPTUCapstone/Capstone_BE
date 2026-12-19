using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.List;

/// <summary>
/// One row of "Lịch trình của tôi". <paramref name="TotalEstimatedCost"/> covers the whole trip when the row stands
/// for one; <paramref name="LateMinutes"/> is how far the plan returns after the traveler's end time (the latest day of
/// a trip), 0 when it is in time and null when the itinerary has no such window.
/// </summary>
public sealed record ItinerarySummaryResponse(
    long ItineraryId,
    long? SchedulingRequestId,
    string? Title,
    int Version,
    string Status,
    DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidTo,
    bool CanManage,
    int StopCount,
    long? OpenNavigationSessionId,
    DateTimeOffset? CreatedAt = null,
    TransportMode? TransportMode = null,
    IReadOnlyList<string>? PreviewStopNames = null,
    long? TripId = null,
    int? DayNo = null,
    int? DayCount = null,
    decimal? TotalEstimatedCost = null,
    int? LateMinutes = null);

public sealed record ItinerarySummaryPage(
    IReadOnlyCollection<ItinerarySummaryResponse> Items,
    int Page,
    int PageSize,
    int TotalCount);