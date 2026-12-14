using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;

namespace TripMate.Application.Features.Itineraries.FillPrompt;

public sealed class CloseFillPromptCommandHandler(
    IApplicationDbContext dbContext,
    IItineraryAccessService accessService)
    : IRequestHandler<CloseFillPromptCommand, Result>
{
    public async Task<Result> Handle(CloseFillPromptCommand command, CancellationToken cancellationToken)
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
                "Only the itinerary owner can change its stops.");
        }

        if (!access.Value.CurrentItinerary.SchedulingRequestId.HasValue)
        {
            return Result.Failure(
                ItineraryErrorCodes.InvalidState,
                "Suggestions are not available for this itinerary.");
        }

        var request = await dbContext.SchedulingRequests
            .SingleAsync(item => item.Id == access.Value.SchedulingRequestId, cancellationToken);
        request.CloseFillPrompt();
        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}