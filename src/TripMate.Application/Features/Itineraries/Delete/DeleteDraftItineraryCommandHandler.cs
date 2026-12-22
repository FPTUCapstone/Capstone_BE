using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Itineraries.Delete;

public sealed class DeleteDraftItineraryCommandHandler(
    IApplicationDbContext dbContext,
    IItineraryAccessService accessService)
    : IRequestHandler<DeleteDraftItineraryCommand, Result>
{
    public async Task<Result> Handle(DeleteDraftItineraryCommand command, CancellationToken cancellationToken)
    {
        var access = await accessService.ResolveCurrentAsync(
            command.ItineraryId,
            command.TravelerUserId,
            trackCurrent: false,
            cancellationToken);
        if (access.IsFailure)
        {
            return Result.Failure(access.ErrorCode!, access.ErrorMessage!);
        }

        if (!access.Value.CanManage)
        {
            return Result.Failure(
                ItineraryErrorCodes.OwnerPermissionRequired,
                "Only the itinerary owner can delete it.");
        }

        // A generated draft is one row per version under its scheduling request; a manual one is a single row.
        var schedulingRequestId = access.Value.CurrentItinerary.SchedulingRequestId;
        if (schedulingRequestId.HasValue && await dbContext.SchedulingRequests.AnyAsync(
                request => request.Id == schedulingRequestId && request.TripId != null,
                cancellationToken))
        {
            // Deleting one day would leave the trip with a hole in it.
            return Result.Failure(
                ItineraryErrorCodes.InvalidState,
                "A day of a multi-day trip cannot be deleted on its own.");
        }

        var versions = await (schedulingRequestId.HasValue
                ? dbContext.Itineraries.Where(itinerary => itinerary.SchedulingRequestId == schedulingRequestId)
                : dbContext.Itineraries.Where(itinerary => itinerary.Id == command.ItineraryId))
            .Include(itinerary => itinerary.Items)
            .ToListAsync(cancellationToken);
        if (versions.Any(itinerary => itinerary.Status != Itinerary.DraftStatus))
        {
            return Result.Failure(ItineraryErrorCodes.InvalidState, "Only a draft itinerary can be deleted.");
        }

        var ids = versions.Select(itinerary => itinerary.Id).ToArray();
        if (await IsReferencedAsync(ids, cancellationToken))
        {
            return Result.Failure(
                ItineraryErrorCodes.InvalidState,
                "This draft is linked to a trip, booking, group, review or pre-trip check and cannot be deleted.");
        }

        // Version operations only record how the draft was edited. Shares and behavior events keep their own copy.
        dbContext.ItineraryVersionOperations.RemoveRange(await dbContext.ItineraryVersionOperations
            .Where(operation => ids.Contains(operation.SourceItineraryId)
                || (operation.ResultItineraryId != null && ids.Contains(operation.ResultItineraryId.Value)))
            .ToListAsync(cancellationToken));
        dbContext.Itineraries.RemoveRange(versions);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A record not checked above (or added meanwhile) still points at the draft: the database keeps it.
            return Result.Failure(
                ItineraryErrorCodes.InvalidState,
                "This draft is linked to other records and cannot be deleted.");
        }

        return Result.Success();
    }

    private async Task<bool> IsReferencedAsync(long[] ids, CancellationToken cancellationToken) =>
        await dbContext.TripSessions.AnyAsync(
            session => ids.Contains(session.ItineraryId) || ids.Contains(session.RequestedItineraryId),
            cancellationToken)
        || await dbContext.ServiceBookings.AnyAsync(
            booking => booking.ItineraryId != null && ids.Contains(booking.ItineraryId.Value),
            cancellationToken)
        || await dbContext.StayInquiries.AnyAsync(
            inquiry => inquiry.ItineraryId != null && ids.Contains(inquiry.ItineraryId.Value),
            cancellationToken)
        || await dbContext.TravelGroups.AnyAsync(group => ids.Contains(group.ItineraryId), cancellationToken)
        || await dbContext.TravelGroupCreationRequests.AnyAsync(
            request => ids.Contains(request.ItineraryId),
            cancellationToken)
        || await dbContext.TripReviews.AnyAsync(
            review => review.ItineraryId != null && ids.Contains(review.ItineraryId.Value),
            cancellationToken)
        || await dbContext.ItineraryPreTripChecks.AnyAsync(
            check => ids.Contains(check.ItineraryId),
            cancellationToken);
}