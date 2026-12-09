using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.PreTripCheck;

/// <summary>
/// On-demand pre-trip check of the current version (TM-234 spec §7.1). It never reads or writes the stored check
/// row and never edits the itinerary (D5). Out-of-scope itineraries (D4) and finished ones answer an empty check.
/// </summary>
public sealed class GetItineraryPreTripCheckQueryHandler(
    IApplicationDbContext dbContext,
    IItineraryAccessService accessService,
    IPreTripCheckEvaluator evaluator,
    IDateTimeProvider clock)
    : IRequestHandler<GetItineraryPreTripCheckQuery, Result<ItineraryPreTripCheckDto>>
{
    public async Task<Result<ItineraryPreTripCheckDto>> Handle(
        GetItineraryPreTripCheckQuery request,
        CancellationToken cancellationToken)
    {
        var accessResult = await accessService.ResolveCurrentAsync(
            request.ItineraryId, request.TravelerUserId, trackCurrent: false, cancellationToken);
        if (accessResult.IsFailure)
        {
            return Result.Failure<ItineraryPreTripCheckDto>(accessResult.ErrorCode!, accessResult.ErrorMessage!);
        }

        var current = accessResult.Value.CurrentItinerary;
        var now = clock.UtcNow;
        if (current.Status != Itinerary.ActiveStatus
            || current.SourceType == Itinerary.BookedTourSourceType
            || !await HasStopAheadAsync(current.Id, now, cancellationToken))
        {
            return Result.Success(Empty(current.Id, now));
        }

        var check = await evaluator.EvaluateAsync(current.Id, cancellationToken);
        if (check is null)
        {
            return Result.Success(Empty(current.Id, now));
        }

        return Result.Success(new ItineraryPreTripCheckDto(
            current.Id,
            check.Date,
            PreTripRiskRules.TimeZoneId,
            now,
            check.WeatherAvailable,
            check.Stops,
            check.Tips));
    }

    /// <summary>Same "over" rule as <c>weather-tips</c>: every timed visit stop has already been left.</summary>
    private async Task<bool> HasStopAheadAsync(long itineraryId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var departures = await dbContext.ItineraryItems
            .AsNoTracking()
            .Where(item => item.ItineraryId == itineraryId
                && item.Kind == ItineraryItemKind.Visit
                && item.PlannedDepartureUtc != null)
            .Select(item => item.PlannedDepartureUtc!.Value)
            .ToListAsync(cancellationToken);
        return departures.Any(departure => departure > now);
    }

    private static ItineraryPreTripCheckDto Empty(long itineraryId, DateTimeOffset now) =>
        new(itineraryId, null, PreTripRiskRules.TimeZoneId, now, false, [], []);
}