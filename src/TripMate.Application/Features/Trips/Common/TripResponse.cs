namespace TripMate.Application.Features.Trips.Common;

public sealed record TripResponse(
    long TripId,
    string? Title,
    DateOnly StartDate,
    int DayCount,
    string TimeZoneId,
    decimal? BudgetVnd,
    TripPlaceDto? Lodging,
    IReadOnlyList<TripDayDto> Days,
    IReadOnlyList<TripPlaceDto> UnplacedPlaces,
    bool IsOwner = true);

public sealed record TripPlaceDto(long PoiId, string Name);

/// <summary>A day of a trip with its current itinerary version.</summary>
public sealed record TripDayDto(
    int DayNo,
    DateOnly Date,
    long ItineraryId,
    long SchedulingRequestId,
    string Status,
    DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidTo,
    int LateMinutes,
    decimal TotalEstimatedCost,
    int StopCount);