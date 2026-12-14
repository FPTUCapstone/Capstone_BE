using TripMate.Application.Features.Trips.Create;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1.Requests;

/// <summary>A day without hours runs from 08:00 to 20:00.</summary>
public sealed record CreateTripRequest(
    string? Title,
    DateOnly StartDate,
    IReadOnlyList<TripDayHours> Days,
    string TimeZoneId,
    decimal StartLatitude,
    decimal StartLongitude,
    decimal ExplorationLatitude,
    decimal ExplorationLongitude,
    decimal SearchRadiusKm,
    TransportMode TransportMode,
    RestPreference RestPreference,
    string? StartLocationName = null,
    long? EndPoiId = null,
    long? LodgingPoiId = null,
    decimal? BudgetVnd = null,
    IReadOnlyList<long>? MandatoryPoiIds = null,
    bool AllowShorterVisits = false,
    bool LunchBreak = false);