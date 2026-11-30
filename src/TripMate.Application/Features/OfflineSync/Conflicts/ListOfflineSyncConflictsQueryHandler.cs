using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.OfflineSync.Conflicts;

/// <summary>Spec 4.2: the Traveler's stored conflict entries of one navigation session, oldest capture first.</summary>
public sealed class ListOfflineSyncConflictsQueryHandler(IApplicationDbContext dbContext)
    : IRequestHandler<ListOfflineSyncConflictsQuery, Result<IReadOnlyList<OfflineSyncConflictEntry>>>
{
    public async Task<Result<IReadOnlyList<OfflineSyncConflictEntry>>> Handle(
        ListOfflineSyncConflictsQuery request,
        CancellationToken cancellationToken)
    {
        var owner = await dbContext.TripSessions
            .AsNoTracking()
            .Where(session => session.Id == request.SessionId)
            .Select(session => (long?)session.TravelerUserId)
            .SingleOrDefaultAsync(cancellationToken);
        if (owner is null)
        {
            return Result.Failure<IReadOnlyList<OfflineSyncConflictEntry>>(
                NavigationErrorCodes.SessionNotFound,
                "The navigation session was not found.");
        }

        if (owner != request.TravelerUserId)
        {
            return Result.Failure<IReadOnlyList<OfflineSyncConflictEntry>>(
                NavigationErrorCodes.AccessDenied,
                "You do not have access to this navigation session.");
        }

        var rows = await dbContext.OfflineSyncItems
            .AsNoTracking()
            .Where(item => item.TravelerUserId == request.TravelerUserId
                && item.Batch.SessionId == request.SessionId
                && item.Outcome == OfflineSyncItem.ConflictOutcome
                && (request.IncludeAcknowledged || item.AcknowledgedAtUtc == null))
            .OrderBy(item => item.ClientTimestampUtc)
            .ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);

        IReadOnlyList<OfflineSyncConflictEntry> entries = rows
            .Select(item => new OfflineSyncConflictEntry(
                item.Id,
                item.ClientRecordId ?? string.Empty,
                item.RecordType ?? "Unknown",
                ReadItemId(item.Payload),
                item.ConflictField ?? string.Empty,
                item.LocalValue ?? string.Empty,
                item.ServerValue ?? string.Empty,
                item.AppliedValue ?? string.Empty,
                item.ClientTimestampUtc ?? item.SyncedAtUtc ?? DateTimeOffset.MinValue,
                item.ResolvedAtUtc ?? item.SyncedAtUtc ?? DateTimeOffset.MinValue,
                item.AcknowledgedAtUtc))
            .ToArray();
        return Result.Success(entries);
    }

    /// <summary>The payload is server-built (spec 5); a malformed one simply has no item id.</summary>
    private static long? ReadItemId(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("itemId", out var itemId) && itemId.TryGetInt64(out var value)
                ? value
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}