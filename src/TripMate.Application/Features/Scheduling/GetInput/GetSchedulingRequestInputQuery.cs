using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Search;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.GetInput;

/// <summary>
/// What the traveler entered when a plan was asked for, so that "plan again" fills the form with that trip
/// (QA 2026-12-19, F07). Only the traveler who asked reads it.
/// </summary>
public sealed record GetSchedulingRequestInputQuery(long SchedulingRequestId, long TravelerUserId)
    : IRequest<Result<SchedulingRequestInput>>
{
    public const string NotFoundCode = "planning.request_not_found";
}

/// <summary>A point of the form. <paramref name="PoiId"/> and <paramref name="Name"/> are null when unknown.</summary>
public sealed record SchedulingInputLocation(decimal Latitude, decimal Longitude, string? Name, long? PoiId);

public sealed record SchedulingTripDay(TimeOnly StartTime, TimeOnly EndTime);

public sealed record SchedulingTripInput(
    string? Title,
    IReadOnlyList<SchedulingTripDay> Days,
    SchedulingInputLocation? Lodging);

/// <summary>
/// For a day of a trip this is the input of the whole trip: the start of day 1, the end place of the last day, every
/// chosen place and the trip budget. <paramref name="UnavailablePlaceCount"/> counts chosen places that can no longer
/// be planned; their names are not given out.
/// </summary>
public sealed record SchedulingRequestInput(
    long SchedulingRequestId,
    DateTimeOffset StartAtUtc,
    string TimeZoneId,
    int AvailableMinutes,
    SchedulingInputLocation Start,
    SchedulingInputLocation Exploration,
    SchedulingInputLocation? EndPoi,
    bool ReturnToStart,
    TransportMode TransportMode,
    decimal SearchRadiusKm,
    decimal? BudgetVnd,
    RestPreference RestPreference,
    bool LunchBreak,
    IReadOnlyList<SelectablePoiDto> MandatoryPois,
    int UnavailablePlaceCount,
    SchedulingTripInput? Trip);