using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Itineraries.Accept;

public sealed class AcceptItineraryCommandHandler(
    IApplicationDbContext dbContext,
    IItineraryAccessService accessService,
    IItineraryMutationLock itineraryMutationLock,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<AcceptItineraryCommand, Result<ItineraryDetailResponse>>
{
    public async Task<Result<ItineraryDetailResponse>> Handle(
        AcceptItineraryCommand request,
        CancellationToken cancellationToken)
    {
        var lockResource = await ItineraryMutationLockResource.ResolveAsync(
            dbContext,
            request.ItineraryId,
            cancellationToken);
        if (lockResource.IsFailure)
        {
            return Result.Failure<ItineraryDetailResponse>(
                lockResource.ErrorCode!,
                lockResource.ErrorMessage!);
        }

        return await dbContext.ExecuteInSerializableTransactionAsync(
            async transactionCancellationToken =>
            {
                await itineraryMutationLock.AcquireForAsync(
                    lockResource.Value,
                    transactionCancellationToken);

                var accessResult = await accessService.ResolveCurrentAsync(
                    request.ItineraryId,
                    request.TravelerUserId,
                    trackCurrent: true,
                    transactionCancellationToken);
                if (accessResult.IsFailure)
                {
                    return Result.Failure<ItineraryDetailResponse>(
                        accessResult.ErrorCode!,
                        accessResult.ErrorMessage!);
                }

                var access = accessResult.Value;
                if (!access.CanManage)
                {
                    return Result.Failure<ItineraryDetailResponse>(
                        ItineraryErrorCodes.OwnerPermissionRequired,
                        "Only the itinerary owner can accept it.");
                }

                // UC-10 multi-day (5.3): accepting one day accepts the trip. A walked day keeps the Active status, so
                // its finished route is checked first and then no day changes. Single-day itineraries are unaffected.
                var tripId = lockResource.Value.TripId;
                if (tripId is not null
                    && await ItineraryNavigationLock.IsRouteFinishedAsync(
                        dbContext,
                        access.SchedulingRequestId,
                        transactionCancellationToken))
                {
                    return Result.Failure<ItineraryDetailResponse>(
                        ItineraryErrorCodes.InvalidState,
                        "This day has already been travelled and can no longer be accepted.");
                }

                var acceptedAt = dateTimeProvider.UtcNow;
                try
                {
                    access.CurrentItinerary.Accept(acceptedAt);
                }
                catch (InvalidOperationException exception)
                {
                    return Result.Failure<ItineraryDetailResponse>(
                        ItineraryErrorCodes.InvalidState,
                        exception.Message);
                }

                if (tripId is not null)
                {
                    await AcceptDraftDaysAsync(
                        tripId.Value,
                        access.SchedulingRequestId,
                        acceptedAt,
                        transactionCancellationToken);
                }

                await dbContext.SaveChangesAsync(transactionCancellationToken);
                return await LoadResponseAsync(
                    access.CurrentItinerary.Id,
                    transactionCancellationToken);
            },
            cancellationToken);
    }

    /// <summary>
    /// The other days of the trip: only a day whose current version is a draft becomes active; active, completed and
    /// cancelled days are left alone.
    /// </summary>
    private async Task AcceptDraftDaysAsync(
        long tripId,
        long acceptedRequestId,
        DateTimeOffset acceptedAt,
        CancellationToken cancellationToken)
    {
        var versions = await dbContext.Itineraries
            .Where(itinerary => itinerary.SchedulingRequest!.TripId == tripId
                && itinerary.SchedulingRequestId != acceptedRequestId)
            .ToListAsync(cancellationToken);
        var currentDrafts = versions
            .GroupBy(version => version.SchedulingRequestId)
            .Select(day => day.OrderByDescending(version => version.Version).ThenByDescending(version => version.Id).First())
            .Where(version => version.Status == Itinerary.DraftStatus);
        foreach (var draft in currentDrafts)
        {
            draft.Accept(acceptedAt);
        }
    }

    private async Task<Result<ItineraryDetailResponse>> LoadResponseAsync(
        long itineraryId,
        CancellationToken cancellationToken)
    {
        var itinerary = await dbContext.Itineraries
            .AsNoTracking()
            .Include(item => item.Items)
            .ThenInclude(item => item.PointOfInterest)
            .ThenInclude(poi => poi!.Category)
            .SingleAsync(item => item.Id == itineraryId, cancellationToken);

        var context = await ItineraryDetailContext.LoadAsync(dbContext, itinerary.SchedulingRequestId, cancellationToken);
        var thumbnails = await GetDetail.GetItineraryDetailQueryHandler.LoadThumbnailsAsync(
            dbContext,
            itinerary,
            cancellationToken);
        return Result.Success(
            GetDetail.GetItineraryDetailQueryHandler.ToResponse(
                itinerary,
                true,
                context.Request,
                context.EndPoi,
                thumbnails: thumbnails,
                tripReturn: context.TripReturn));
    }
}