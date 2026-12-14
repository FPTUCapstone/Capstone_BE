using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Trips.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Trips.Create;

public sealed record TripDayHours(TimeOnly? StartTime = null, TimeOnly? EndTime = null)
{
    public static readonly TimeOnly DefaultStartTime = new(8, 0);
    public static readonly TimeOnly DefaultEndTime = new(20, 0);

    public TimeOnly Start => StartTime ?? DefaultStartTime;

    public TimeOnly End => EndTime ?? DefaultEndTime;
}

public sealed record CreateTripCommand(
    long TravelerUserId,
    Guid IdempotencyKey,
    string? Title,
    DateOnly StartDate,
    IReadOnlyList<TripDayHours> Days,
    string TimeZoneId,
    decimal StartLatitude,
    decimal StartLongitude,
    string? StartLocationName,
    decimal ExplorationLatitude,
    decimal ExplorationLongitude,
    decimal SearchRadiusKm,
    long? EndPoiId,
    long? LodgingPoiId,
    TransportMode TransportMode,
    decimal? BudgetVnd,
    IReadOnlyList<long>? MandatoryPoiIds,
    RestPreference RestPreference,
    bool AllowShorterVisits = false,
    bool LunchBreak = false)
    : IRequest<Result<TripResponse>>
{
    public const int MaxChosenPlacesPerDay = 6;
}