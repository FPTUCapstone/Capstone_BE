using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.RecommendationFeedback.Derived;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.OfflineSync.Submit;

/// <summary>
/// UC-70 spec section 6. One transaction per batch: the session is loaded once, every record is validated and
/// applied in capture order, each keyed record leaves an inbox row, and one save behind the row-version fence
/// commits everything or nothing. A retry of the same records is answered from the stored rows (BR-166, R2).
/// </summary>
public sealed class SubmitOfflineSyncCommandHandler(
    IApplicationDbContext dbContext,
    IItineraryAccessService itineraryAccessService,
    IDateTimeProvider clock,
    OfflineSyncOptions? options = null,
    NavigationSessionOptions? navigationOptions = null,
    ILogger<SubmitOfflineSyncCommandHandler>? logger = null)
    : IRequestHandler<SubmitOfflineSyncCommand, Result<OfflineSyncResponse>>
{
    private const int MaxAttempts = 3;

    private readonly OfflineSyncOptions _options = options ?? new OfflineSyncOptions();
    private readonly NavigationSessionOptions _navigationOptions = navigationOptions ?? new NavigationSessionOptions();

    public async Task<Result<OfflineSyncResponse>> Handle(
        SubmitOfflineSyncCommand request,
        CancellationToken cancellationToken)
    {
        var records = request.Records ?? [];
        if (records.Count > _options.MaxRecordsPerBatch)
        {
            OfflineSyncMetrics.RecordBatch("rejected");
            return Result.Failure<OfflineSyncResponse>(
                OfflineSyncErrorCodes.BatchTooLarge,
                $"An offline sync request may carry at most {_options.MaxRecordsPerBatch} records.");
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var result = await dbContext.ExecuteInTransactionAsync(
                    transactionCancellationToken => ProcessAsync(request, records, transactionCancellationToken),
                    cancellationToken);
                OfflineSyncMetrics.RecordBatch(result.IsSuccess ? "accepted" : "rejected");
                return result;
            }
            catch (Exception exception) when (attempt < MaxAttempts
                && (exception is DbUpdateConcurrencyException
                    || dbContext.IsDeadlock(exception)
                    || (exception is DbUpdateException updateException
                        && dbContext.IsOfflineSyncUniqueConflict(updateException))))
            {
                // A concurrent request won the row-version fence or the unique index: re-run against fresh state,
                // where the winner's rows are now echoed instead of inserted again.
                dbContext.ClearTrackedEntities();
            }
        }
    }

    private async Task<Result<OfflineSyncResponse>> ProcessAsync(
        SubmitOfflineSyncCommand request,
        IReadOnlyList<OfflineSyncRecordInput> records,
        CancellationToken cancellationToken)
    {
        // Split: three collections in one query would multiply into a cartesian product.
        var session = await dbContext.TripSessions
            .AsSplitQuery()
            .Include(candidate => candidate.Itinerary)
            .ThenInclude(itinerary => itinerary.SchedulingRequest)
            .Include(candidate => candidate.Itinerary)
            .ThenInclude(itinerary => itinerary.Items)
            .Include(candidate => candidate.Items)
            .Include(candidate => candidate.StateHistory)
            .SingleOrDefaultAsync(candidate => candidate.Id == request.SessionId, cancellationToken);
        if (session is null)
        {
            return Result.Failure<OfflineSyncResponse>(
                NavigationErrorCodes.SessionNotFound,
                "The navigation session was not found.");
        }

        if (session.TravelerUserId != request.TravelerUserId)
        {
            return AccessDenied();
        }

        var access = await dbContext.ExecuteWithSerializableReadsAsync(
            readCancellationToken => itineraryAccessService.ResolveCurrentAsync(
                session.RequestedItineraryId,
                request.TravelerUserId,
                trackCurrent: false,
                readCancellationToken),
            cancellationToken);
        if (access.IsFailure)
        {
            return AccessDenied();
        }

        var nowUtc = clock.UtcNow;
        var batch = await dbContext.OfflineSyncBatches
            .Include(candidate => candidate.Items)
            .SingleOrDefaultAsync(candidate => candidate.BatchId == request.BatchId, cancellationToken);
        if (batch is not null
            && (batch.TravelerUserId != request.TravelerUserId || batch.SessionId != session.Id))
        {
            return Result.Failure<OfflineSyncResponse>(
                OfflineSyncErrorCodes.BatchIdConflict,
                "The batch id was already used by another Traveler or for another session.");
        }

        if (batch is null)
        {
            batch = OfflineSyncBatch.Create(
                session, request.TravelerUserId, request.BatchId, request.DeviceId!, nowUtc);
            dbContext.OfflineSyncBatches.Add(batch);
        }

        var echo = await LoadStoredOutcomesAsync(request.TravelerUserId, records, cancellationToken);
        var slots = new Slot[records.Count];
        var gpsPoints = new List<(decimal Latitude, decimal Longitude, DateTimeOffset RecordedAtUtc)>();
        var signals = new List<(long ItemId, RecommendationEventType EventType, DateTimeOffset At)>();
        var appliedCount = 0;

        foreach (var index in Enumerable.Range(0, records.Count)
            .OrderBy(position => records[position].CapturedAtUtc ?? DateTimeOffset.MaxValue)
            .ThenBy(position => position))
        {
            var record = records[index];
            var keyed = OfflineSyncRecordValidator.IsKeyed(record);
            if (keyed && echo.TryGetValue(record.ClientRecordId!, out var stored))
            {
                slots[index] = EchoStored(stored, session.Id);
                continue;
            }

            var reason = OfflineSyncRecordValidator.Validate(
                record, session.StartedAtUtc!.Value, nowUtc, _navigationOptions.ClientClockSkewTolerance);
            if (reason is not null)
            {
                var rejected = new Slot(OfflineSyncOutcomes.Rejected, reason, null, null, null);
                if (keyed)
                {
                    var item = OfflineSyncItem.Rejected(batch, Data(record, nowUtc, null), reason, nowUtc);
                    rejected = rejected with { Entity = item };
                    echo[record.ClientRecordId!] = new StoredItem(
                        0, record.Type ?? "Unknown", rejected.Outcome, reason, null, session.Id)
                    {
                        Entity = item,
                    };
                }

                slots[index] = rejected;
                continue;
            }

            var applied = OfflineSyncRecordApplier.Apply(
                session, record, nowUtc, _navigationOptions.ClientClockSkewTolerance);
            var data = Data(record, nowUtc, applied.EffectiveAtUtc);
            var entity = applied.Outcome switch
            {
                OfflineSyncOutcomes.Applied => OfflineSyncItem.Applied(batch, data, nowUtc),
                OfflineSyncOutcomes.Replayed => OfflineSyncItem.Replayed(batch, data, nowUtc),
                OfflineSyncOutcomes.Conflict => OfflineSyncItem.Conflict(
                    batch, data, applied.Conflict!.Field, applied.Conflict.LocalValue,
                    applied.Conflict.ServerValue, applied.Conflict.AppliedValue, nowUtc),
                _ => OfflineSyncItem.Rejected(batch, data, applied.ReasonCode!, nowUtc),
            };

            if (applied.Outcome == OfflineSyncOutcomes.Applied)
            {
                appliedCount++;
                if (record.Type == OfflineSyncRecordTypes.GpsPoint)
                {
                    var recordedAtUtc = record.CapturedAtUtc!.Value;
                    dbContext.TripLocationLogs.Add(TripLocationLog.Create(
                        session, record.Latitude!.Value, record.Longitude!.Value, recordedAtUtc, nowUtc, isOfflineCaptured: true));
                    gpsPoints.Add((record.Latitude.Value, record.Longitude.Value, recordedAtUtc));
                }
                else if (record.Type is OfflineSyncRecordTypes.ItemReached or OfflineSyncRecordTypes.ItemSkipped)
                {
                    signals.Add((
                        record.ItemId!.Value,
                        record.Type == OfflineSyncRecordTypes.ItemReached
                            ? RecommendationEventType.Like
                            : RecommendationEventType.Skip,
                        applied.EffectiveAtUtc ?? nowUtc));
                }
            }

            slots[index] = new Slot(applied.Outcome, applied.ReasonCode, applied.Conflict, entity, null);
            echo[record.ClientRecordId!] = new StoredItem(
                0, record.Type!, applied.Outcome, applied.ReasonCode, applied.Conflict, session.Id)
            {
                Entity = entity,
            };
        }

        var positionMoved = await MoveCurrentPositionAsync(session, gpsPoints, cancellationToken);
        if (appliedCount > 0)
        {
            session.MarkSynced(nowUtc);
        }

        var expired = session.ExpireIfDue(nowUtc);
        batch.Recalculate(nowUtc);
        if (appliedCount > 0 || positionMoved || expired)
        {
            dbContext.MarkTripSessionProgressForConcurrencyCheck(session);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        // UC-10 item 6: only a real transition is a signal; a replay, a conflict or a rejection records nothing.
        foreach (var (itemId, eventType, at) in signals)
        {
            await new DerivedBehaviorSignalRecorder(dbContext, logger)
                .RecordNavigationAsync(session, itemId, eventType, at, cancellationToken);
        }

        var results = Enumerable.Range(0, records.Count)
            .Select(index => ToResult(index, records[index], slots[index]))
            .ToArray();
        var summary = new OfflineSyncSummary(
            results.Length,
            results.Count(result => result.Outcome == OfflineSyncOutcomes.Applied),
            results.Count(result => result.Outcome == OfflineSyncOutcomes.Replayed),
            results.Count(result => result.Outcome == OfflineSyncOutcomes.Conflict),
            results.Count(result => result.Outcome == OfflineSyncOutcomes.Rejected));
        RecordOutcomes(summary);
        logger?.LogInformation(
            "Offline sync for session {SessionId}: {Total} records, {Applied} applied, {Replayed} replayed, {Conflicts} conflicts, {Rejected} rejected.",
            session.Id, summary.Total, summary.Applied, summary.Replayed, summary.Conflicts, summary.Rejected);

        var sessionResponse = await ActiveRouteNavigationProjection.EnrichAsync(
            dbContext, NavigationSessionResponse.From(session, session.Itinerary), cancellationToken);
        return Result.Success(new OfflineSyncResponse(
            batch.BatchId, batch.Status, nowUtc, summary, results, sessionResponse));
    }

    private async Task<Dictionary<string, StoredItem>> LoadStoredOutcomesAsync(
        long travelerUserId,
        IReadOnlyList<OfflineSyncRecordInput> records,
        CancellationToken cancellationToken)
    {
        var keys = records
            .Where(OfflineSyncRecordValidator.IsKeyed)
            .Select(record => record.ClientRecordId!)
            .Distinct()
            .ToArray();
        // The unique key is a case-insensitive SQL Server column, so the lookup must be too.
        var stored = new Dictionary<string, StoredItem>(StringComparer.OrdinalIgnoreCase);
        if (keys.Length == 0)
        {
            return stored;
        }

        var rows = await dbContext.OfflineSyncItems
            .AsNoTracking()
            .Where(item => item.TravelerUserId == travelerUserId && keys.Contains(item.ClientRecordId!))
            .Select(item => new
            {
                item.Id,
                item.ClientRecordId,
                item.RecordType,
                item.Outcome,
                item.ErrorMessage,
                item.ConflictField,
                item.LocalValue,
                item.ServerValue,
                item.AppliedValue,
                SessionId = item.Batch.SessionId,
            })
            .ToListAsync(cancellationToken);

        foreach (var row in rows)
        {
            stored[row.ClientRecordId!] = new StoredItem(
                row.Id,
                row.RecordType ?? "Unknown",
                row.Outcome ?? OfflineSyncOutcomes.Applied,
                row.ErrorMessage,
                row.ConflictField is null
                    ? null
                    : new OfflineSyncConflictData(row.ConflictField, row.LocalValue ?? string.Empty,
                        row.ServerValue ?? string.Empty, row.AppliedValue ?? string.Empty),
                row.SessionId);
        }

        return stored;
    }

    /// <summary>Stored-outcome echo (R2): the record is never evaluated again.</summary>
    private static Slot EchoStored(StoredItem stored, long sessionId)
    {
        if (stored.SessionId != sessionId)
        {
            return new Slot(OfflineSyncOutcomes.Rejected, OfflineSyncReasonCodes.ClientRecordIdReused, null, null, null);
        }

        return stored.Outcome switch
        {
            OfflineSyncOutcomes.Conflict => new Slot(
                OfflineSyncOutcomes.Conflict, null, stored.Conflict, stored.Entity, stored.Id),
            OfflineSyncOutcomes.Rejected => new Slot(
                OfflineSyncOutcomes.Rejected, stored.ReasonCode, null, stored.Entity, stored.Id),
            _ => new Slot(OfflineSyncOutcomes.Replayed, null, null, null, null),
        };
    }

    /// <summary>D6: the session position follows the newest accepted point, never an older one.</summary>
    private async Task<bool> MoveCurrentPositionAsync(
        TripSession session,
        List<(decimal Latitude, decimal Longitude, DateTimeOffset RecordedAtUtc)> gpsPoints,
        CancellationToken cancellationToken)
    {
        if (gpsPoints.Count == 0)
        {
            return false;
        }

        var newest = gpsPoints.MaxBy(point => point.RecordedAtUtc);
        var latestStored = await dbContext.TripLocationLogs
            .AsNoTracking()
            .Where(log => log.SessionId == session.Id)
            .MaxAsync(log => (DateTimeOffset?)log.RecordedAtUtc, cancellationToken);
        if (latestStored is { } stored && newest.RecordedAtUtc <= stored)
        {
            return false;
        }

        session.RecordPosition(newest.Latitude, newest.Longitude);
        return true;
    }

    private static OfflineSyncItemData Data(
        OfflineSyncRecordInput record,
        DateTimeOffset fallbackCapturedAtUtc,
        DateTimeOffset? effectiveAtUtc) =>
        new(
            record.ClientRecordId!,
            record.Type ?? "Unknown",
            record.CapturedAtUtc?.ToUniversalTime() ?? fallbackCapturedAtUtc,
            record.LocalVersion,
            record.ItemId,
            effectiveAtUtc,
            record.NoteText,
            record.PhotoRef);

    private static OfflineSyncRecordResult ToResult(int index, OfflineSyncRecordInput record, Slot slot)
    {
        var conflictId = slot.Entity?.Id is > 0 ? slot.Entity.Id : slot.StoredId;
        return new OfflineSyncRecordResult(
            index,
            OfflineSyncRecordValidator.IsKeyed(record) ? record.ClientRecordId : null,
            record.Type ?? "Unknown",
            slot.Outcome,
            slot.ReasonCode,
            slot.Outcome == OfflineSyncOutcomes.Conflict && slot.Conflict is { } conflict
                ? new OfflineSyncConflictResponse(
                    conflictId ?? 0, conflict.Field, conflict.LocalValue, conflict.ServerValue, conflict.AppliedValue)
                : null);
    }

    private static void RecordOutcomes(OfflineSyncSummary summary)
    {
        OfflineSyncMetrics.RecordRecord(OfflineSyncOutcomes.Applied, summary.Applied);
        OfflineSyncMetrics.RecordRecord(OfflineSyncOutcomes.Replayed, summary.Replayed);
        OfflineSyncMetrics.RecordRecord(OfflineSyncOutcomes.Conflict, summary.Conflicts);
        OfflineSyncMetrics.RecordRecord(OfflineSyncOutcomes.Rejected, summary.Rejected);
    }

    private static Result<OfflineSyncResponse> AccessDenied() =>
        Result.Failure<OfflineSyncResponse>(
            NavigationErrorCodes.AccessDenied,
            "You do not have access to this navigation session.");

    private sealed record Slot(
        string Outcome,
        string? ReasonCode,
        OfflineSyncConflictData? Conflict,
        OfflineSyncItem? Entity,
        long? StoredId);

    private sealed record StoredItem(
        long Id,
        string RecordType,
        string Outcome,
        string? ReasonCode,
        OfflineSyncConflictData? Conflict,
        long? SessionId)
    {
        public OfflineSyncItem? Entity { get; init; }
    }
}