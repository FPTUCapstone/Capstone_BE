using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.OfflineSync.Conflicts;

/// <summary>
/// Spec 4.3: stamps the Traveler's review of one conflict entry. Idempotent: a second call succeeds and keeps the
/// first acknowledgement time. A row that is not the caller's conflict of that session is "not found".
/// </summary>
public sealed class AcknowledgeOfflineSyncConflictCommandHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider clock)
    : IRequestHandler<AcknowledgeOfflineSyncConflictCommand, Result>
{
    public async Task<Result> Handle(
        AcknowledgeOfflineSyncConflictCommand request,
        CancellationToken cancellationToken)
    {
        var owner = await dbContext.TripSessions
            .AsNoTracking()
            .Where(session => session.Id == request.SessionId)
            .Select(session => (long?)session.TravelerUserId)
            .SingleOrDefaultAsync(cancellationToken);
        if (owner is null)
        {
            return Result.Failure(NavigationErrorCodes.SessionNotFound, "The navigation session was not found.");
        }

        if (owner != request.TravelerUserId)
        {
            return Result.Failure(NavigationErrorCodes.AccessDenied, "You do not have access to this navigation session.");
        }

        var item = await dbContext.OfflineSyncItems
            .SingleOrDefaultAsync(
                candidate => candidate.Id == request.ConflictId
                    && candidate.TravelerUserId == request.TravelerUserId
                    && candidate.Batch.SessionId == request.SessionId
                    && candidate.Outcome == OfflineSyncItem.ConflictOutcome,
                cancellationToken);
        if (item is null)
        {
            return Result.Failure(OfflineSyncErrorCodes.ConflictNotFound, "The conflict entry was not found.");
        }

        if (item.AcknowledgedAtUtc is null)
        {
            item.Acknowledge(clock.UtcNow);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return Result.Success();
    }
}