using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.OfflineSync.Submit;

/// <summary>The local, server and applied value of one resolved conflict (BR-165).</summary>
public sealed record OfflineSyncConflictData(string Field, string LocalValue, string ServerValue, string AppliedValue);

/// <summary>What happened to one validated record. <c>EffectiveAtUtc</c> is set for an applied state record.</summary>
public sealed record OfflineSyncApplyResult(
    string Outcome,
    string? ReasonCode = null,
    OfflineSyncConflictData? Conflict = null,
    DateTimeOffset? EffectiveAtUtc = null)
{
    public static OfflineSyncApplyResult Applied(DateTimeOffset? effectiveAtUtc = null) =>
        new(OfflineSyncOutcomes.Applied, EffectiveAtUtc: effectiveAtUtc);

    public static OfflineSyncApplyResult Replayed() => new(OfflineSyncOutcomes.Replayed);

    public static OfflineSyncApplyResult Rejected(string reasonCode) =>
        new(OfflineSyncOutcomes.Rejected, reasonCode);

    public static OfflineSyncApplyResult Conflicted(OfflineSyncConflictData conflict) =>
        new(OfflineSyncOutcomes.Conflict, Conflict: conflict);
}

/// <summary>
/// Checks 5-8 of spec 3.2 for one record that already passed <see cref="OfflineSyncRecordValidator"/>. State
/// records go through the existing <see cref="TripSession"/> methods unchanged, so a Completed or Interrupted
/// session is never modified (R1); GPS points never touch the session here.
/// </summary>
public static class OfflineSyncRecordApplier
{
    public static OfflineSyncApplyResult Apply(
        TripSession session,
        OfflineSyncRecordInput record,
        DateTimeOffset nowUtc,
        TimeSpan clockSkewTolerance)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(record);
        var capturedAtUtc = record.CapturedAtUtc!.Value;

        // Check 5: an emergency-stopped departure is not backfilled, GPS included.
        if (session.FsmState == TripSession.InterruptedState)
        {
            return OfflineSyncApplyResult.Rejected(OfflineSyncReasonCodes.SessionInterrupted);
        }

        // Check 6: nothing is captured after the session ended, or after it expires while it is still open.
        if ((session.EndedAtUtc ?? session.ExpiresAtUtc) is { } endsAtUtc && capturedAtUtc > endsAtUtc)
        {
            return OfflineSyncApplyResult.Rejected(OfflineSyncReasonCodes.CapturedAfterSessionEnd);
        }

        // Check 7: historical captures (GPS, Note, Photo) are valid on open and Completed sessions up to session end.
        if (record.Type is OfflineSyncRecordTypes.GpsPoint
            or OfflineSyncRecordTypes.Note
            or OfflineSyncRecordTypes.Photo)
        {
            return OfflineSyncApplyResult.Applied();
        }

        // Check 8: state records.
        var effectiveAtUtc = session.ResolveOfflineEventTime(capturedAtUtc, nowUtc, clockSkewTolerance);
        return record.Type switch
        {
            OfflineSyncRecordTypes.ItemReached => Reach(session, record.ItemId!.Value, capturedAtUtc, effectiveAtUtc),
            OfflineSyncRecordTypes.ItemSkipped => Skip(session, record.ItemId!.Value, effectiveAtUtc),
            OfflineSyncRecordTypes.Departed => FromProgress(session.Depart(effectiveAtUtc), effectiveAtUtc),
            OfflineSyncRecordTypes.Finished => session.Finish(effectiveAtUtc)
                ? OfflineSyncApplyResult.Applied(effectiveAtUtc)
                : OfflineSyncApplyResult.Replayed(),
            _ => throw new InvalidOperationException($"Unsupported offline sync record type '{record.Type}'."),
        };
    }

    private static OfflineSyncApplyResult Reach(
        TripSession session,
        long itemId,
        DateTimeOffset capturedAtUtc,
        DateTimeOffset effectiveAtUtc)
    {
        var item = session.Items.SingleOrDefault(candidate => candidate.ItineraryItemId == itemId);

        // Table 3.1: the server skipped the item after the device captured the reach. Only an open session can
        // carry this conflict; a Completed one rejects the record through the domain method instead (R1).
        if (item is { Status: TripSessionItem.SkippedStatus, SkippedAtUtc: { } skippedAtUtc }
            && skippedAtUtc > capturedAtUtc
            && session.FsmState != TripSession.CompletedState)
        {
            return OfflineSyncApplyResult.Conflicted(new OfflineSyncConflictData(
                OfflineSyncConflictFields.ItemStatus,
                TripSessionItem.ReachedStatus,
                TripSessionItem.SkippedStatus,
                TripSessionItem.SkippedStatus));
        }

        return FromProgress(session.ReachItem(itemId, effectiveAtUtc), effectiveAtUtc);
    }

    private static OfflineSyncApplyResult Skip(TripSession session, long itemId, DateTimeOffset effectiveAtUtc)
    {
        var progress = session.SkipItem(itemId, effectiveAtUtc);
        return progress == TripSessionProgressOutcome.AlreadyReached
            ? OfflineSyncApplyResult.Conflicted(new OfflineSyncConflictData(
                OfflineSyncConflictFields.ItemStatus,
                TripSessionItem.SkippedStatus,
                TripSessionItem.ReachedStatus,
                TripSessionItem.ReachedStatus))
            : FromProgress(progress, effectiveAtUtc);
    }

    private static OfflineSyncApplyResult FromProgress(TripSessionProgressOutcome progress, DateTimeOffset effectiveAtUtc) =>
        progress switch
        {
            TripSessionProgressOutcome.Applied => OfflineSyncApplyResult.Applied(effectiveAtUtc),
            TripSessionProgressOutcome.Replayed => OfflineSyncApplyResult.Replayed(),
            TripSessionProgressOutcome.NotInSnapshot =>
                OfflineSyncApplyResult.Rejected(OfflineSyncReasonCodes.ItemNotInSnapshot),
            TripSessionProgressOutcome.SessionCompleted =>
                OfflineSyncApplyResult.Rejected(OfflineSyncReasonCodes.SessionCompleted),
            TripSessionProgressOutcome.SessionInterrupted =>
                OfflineSyncApplyResult.Rejected(OfflineSyncReasonCodes.SessionInterrupted),
            _ => throw new InvalidOperationException($"Unexpected navigation progress outcome '{progress}'."),
        };
}