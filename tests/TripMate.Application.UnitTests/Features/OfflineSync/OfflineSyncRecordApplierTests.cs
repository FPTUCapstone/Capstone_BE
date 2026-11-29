using FluentAssertions;

using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.OfflineSync.Submit;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.OfflineSync;

/// <summary>Spec 3.1 (open session), 3.2 checks 5-8 and the Completed table (R1), 3.3 (R3).</summary>
public sealed class OfflineSyncRecordApplierTests
{
    private static readonly DateTimeOffset StartedAtUtc = new(2026, 10, 20, 1, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExpiresAtUtc = StartedAtUtc.AddHours(12);
    private static readonly DateTimeOffset NowUtc = StartedAtUtc.AddHours(8);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    // ---- GPS ----------------------------------------------------------------------------------

    [Fact]
    public void Gps_OnAnOpenSession_IsAppliedAndTheSessionStateIsUntouched()
    {
        var session = CreateSession();
        var historyCount = session.StateHistory.Count;

        var result = Apply(session, Gps(At(30)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        session.FsmState.Should().Be(TripSession.NavigatingState);
        session.StateHistory.Should().HaveCount(historyCount);
        session.Items.Should().OnlyContain(item => item.Status == TripSessionItem.PendingStatus);
    }

    // ---- Open session: reach ------------------------------------------------------------------

    [Fact]
    public void Reach_OnAPendingItem_IsAppliedAtTheCapturedTimeAndEntersExploring()
    {
        var session = CreateSession();

        var result = Apply(session, Reach(1002, At(40)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        result.EffectiveAtUtc.Should().Be(At(40));
        Item(session, 1002).ReachedAtUtc.Should().Be(At(40));
        session.FsmState.Should().Be(TripSession.ExploringState);
        session.ExploringItemId.Should().Be(1002);
    }

    [Fact]
    public void Reach_OnAReachedItem_IsReplayedAndKeepsTheFirstTime()
    {
        var session = CreateSession();
        Apply(session, Reach(1001, At(20)));

        var result = Apply(session, Reach(1001, At(50)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Replayed);
        Item(session, 1001).ReachedAtUtc.Should().Be(At(20));
    }

    [Fact]
    public void Reach_OnAnItemSkippedBeforeTheCapturedTime_IsAnAppliedRevisit()
    {
        var session = CreateSession();
        Apply(session, Skip(1001, At(10)));

        var result = Apply(session, Reach(1001, At(30)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        Item(session, 1001).ReachedAtUtc.Should().Be(At(30));
    }

    [Fact]
    public void Reach_OnAnItemSkippedAfterTheCapturedTime_IsAConflictAndTheServerSkipStands()
    {
        var session = CreateSession();
        Apply(session, Skip(1001, At(60)));

        var result = Apply(session, Reach(1001, At(30)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Conflict);
        result.Conflict.Should().BeEquivalentTo(new OfflineSyncConflictData(
            OfflineSyncConflictFields.ItemStatus, "Reached", "Skipped", "Skipped"));
        Item(session, 1001).Status.Should().Be(TripSessionItem.SkippedStatus);
        Item(session, 1001).ReachedAtUtc.Should().BeNull();
    }

    [Fact]
    public void Reach_OnAnItemOutsideTheSnapshot_IsRejected()
    {
        var result = Apply(CreateSession(), Reach(9999, At(10)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Rejected);
        result.ReasonCode.Should().Be(OfflineSyncReasonCodes.ItemNotInSnapshot);
    }

    // ---- Open session: skip -------------------------------------------------------------------

    [Fact]
    public void Skip_OnAPendingItem_IsApplied()
    {
        var session = CreateSession();

        var result = Apply(session, Skip(1003, At(15)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        Item(session, 1003).SkippedAtUtc.Should().Be(At(15));
    }

    [Fact]
    public void Skip_OnASkippedItem_IsReplayed()
    {
        var session = CreateSession();
        Apply(session, Skip(1003, At(15)));

        Apply(session, Skip(1003, At(25))).Outcome.Should().Be(OfflineSyncOutcomes.Replayed);
        Item(session, 1003).SkippedAtUtc.Should().Be(At(15));
    }

    [Fact]
    public void Skip_OnAReachedItem_IsAConflictAndTheServerReachStands()
    {
        var session = CreateSession();
        Apply(session, Reach(1001, At(20)));

        var result = Apply(session, Skip(1001, At(10)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Conflict);
        result.Conflict.Should().BeEquivalentTo(new OfflineSyncConflictData(
            OfflineSyncConflictFields.ItemStatus, "Skipped", "Reached", "Reached"));
        Item(session, 1001).Status.Should().Be(TripSessionItem.ReachedStatus);
        Item(session, 1001).SkippedAtUtc.Should().BeNull();
    }

    [Fact]
    public void Skip_OnAnItemOutsideTheSnapshot_IsRejected()
    {
        var result = Apply(CreateSession(), Skip(9999, At(10)));

        result.ReasonCode.Should().Be(OfflineSyncReasonCodes.ItemNotInSnapshot);
    }

    // ---- Open session: depart / finish --------------------------------------------------------

    [Fact]
    public void Depart_WhileExploring_IsAppliedAndBackToNavigating()
    {
        var session = CreateSession();
        Apply(session, Reach(1001, At(20)));

        var result = Apply(session, Departed(At(50)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        session.FsmState.Should().Be(TripSession.NavigatingState);
        session.StateHistory.Last().ChangedAtUtc.Should().Be(At(50));
    }

    [Fact]
    public void Depart_WhileNavigating_IsReplayed()
    {
        var session = CreateSession();
        var historyCount = session.StateHistory.Count;

        Apply(session, Departed(At(50))).Outcome.Should().Be(OfflineSyncOutcomes.Replayed);
        session.StateHistory.Should().HaveCount(historyCount);
    }

    [Fact]
    public void Finish_OnAnOpenSession_IsAppliedWithTheResolvedTime()
    {
        var session = CreateSession();

        var result = Apply(session, Finished(At(90)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        result.EffectiveAtUtc.Should().Be(At(90));
        session.FsmState.Should().Be(TripSession.CompletedState);
        session.CompletionReason.Should().Be(TripSession.TravelerStoppedReason);
        session.EndedAtUtc.Should().Be(At(90));
    }

    [Fact]
    public void ARouteFinishingReach_ClosesTheSessionSoLaterStateRecordsFollowTheCompletedRules()
    {
        var session = CreateSession();
        Apply(session, Reach(1001, At(10)));
        Apply(session, Reach(1002, At(20)));
        Apply(session, Reach(1003, At(30))).Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        session.CompletionReason.Should().Be(TripSession.RouteFinishedReason);

        // Captured at the closing instant (not after it), so check 6 passes and the Completed rules decide.
        var later = Apply(session, Departed(At(30)));

        later.Outcome.Should().Be(OfflineSyncOutcomes.Rejected);
        later.ReasonCode.Should().Be(OfflineSyncReasonCodes.SessionCompleted);
    }

    // ---- Checks 5 and 6 ----------------------------------------------------------------------

    [Theory]
    [InlineData(OfflineSyncRecordTypes.GpsPoint)]
    [InlineData(OfflineSyncRecordTypes.ItemReached)]
    [InlineData(OfflineSyncRecordTypes.ItemSkipped)]
    [InlineData(OfflineSyncRecordTypes.Departed)]
    [InlineData(OfflineSyncRecordTypes.Finished)]
    public void AnInterruptedSession_RejectsEveryKindIncludingGps(string type)
    {
        var session = CreateSession();
        session.InterruptForEmergency(At(60), "EmergencyStopped");

        var result = Apply(session, Record(type, At(30)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Rejected);
        result.ReasonCode.Should().Be(OfflineSyncReasonCodes.SessionInterrupted);
        session.FsmState.Should().Be(TripSession.InterruptedState);
    }

    [Theory]
    [InlineData(OfflineSyncRecordTypes.GpsPoint)]
    [InlineData(OfflineSyncRecordTypes.ItemReached)]
    [InlineData(OfflineSyncRecordTypes.Departed)]
    public void ACapturedTimeAfterTheExpiryOfAnOpenSession_IsRejectedForEveryKind(string type)
    {
        var session = CreateSession();

        var result = Apply(session, Record(type, ExpiresAtUtc.AddTicks(1)), now: ExpiresAtUtc.AddHours(5));

        result.ReasonCode.Should().Be(OfflineSyncReasonCodes.CapturedAfterSessionEnd);
        Item(session, 1001).Status.Should().Be(TripSessionItem.PendingStatus);
    }

    [Fact]
    public void ACapturedTimeExactlyAtTheExpiryOfAnOpenSession_IsStillValid()
    {
        var session = CreateSession();

        var result = Apply(session, Gps(ExpiresAtUtc), now: ExpiresAtUtc.AddHours(5));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Applied);
    }

    [Fact]
    public void ARecordCapturedAfterACompletedSessionEnded_IsRejected()
    {
        var session = CreateSession();
        session.Finish(At(60));

        Apply(session, Gps(At(60).AddTicks(1))).ReasonCode.Should().Be(OfflineSyncReasonCodes.CapturedAfterSessionEnd);
        Apply(session, Reach(1001, At(61))).ReasonCode.Should().Be(OfflineSyncReasonCodes.CapturedAfterSessionEnd);
    }

    // ---- R1: Completed session ---------------------------------------------------------------

    [Fact]
    public void CompletedSession_BackfillsGpsCapturedUpToTheEnd()
    {
        var session = CompletedSessionWith(reached: 1001, skipped: 1002);

        Apply(session, Gps(At(100))).Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        Apply(session, Gps(At(180))).Outcome.Should().Be(OfflineSyncOutcomes.Applied);
    }

    [Fact]
    public void CompletedSession_ReachOnAReachedItemIsReplayed()
    {
        var session = CompletedSessionWith(reached: 1001, skipped: 1002);

        Apply(session, Reach(1001, At(100))).Outcome.Should().Be(OfflineSyncOutcomes.Replayed);
    }

    [Theory]
    [InlineData(1002)]
    [InlineData(1003)]
    public void CompletedSession_ReachOnASkippedOrPendingItemIsRejectedAsSessionCompleted(long itemId)
    {
        var session = CompletedSessionWith(reached: 1001, skipped: 1002);

        var result = Apply(session, Reach(itemId, At(100)));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Rejected);
        result.ReasonCode.Should().Be(OfflineSyncReasonCodes.SessionCompleted);
        Item(session, itemId).ReachedAtUtc.Should().BeNull();
    }

    [Fact]
    public void CompletedSession_ReachOnAnItemSkippedAfterTheCapturedTimeIsNotAConflictItIsRejected()
    {
        var session = CompletedSessionWith(reached: 1001, skipped: 1002);

        // 1002 was skipped at minute 5; the record was captured at minute 2, i.e. before the server skip.
        var result = Apply(session, Reach(1002, At(2)));

        result.ReasonCode.Should().Be(OfflineSyncReasonCodes.SessionCompleted);
        result.Conflict.Should().BeNull();
    }

    [Fact]
    public void CompletedSession_SkipOnASkippedItemIsReplayed_OnAReachedItemIsAConflict_OnAPendingItemIsRejected()
    {
        var session = CompletedSessionWith(reached: 1001, skipped: 1002);

        Apply(session, Skip(1002, At(100))).Outcome.Should().Be(OfflineSyncOutcomes.Replayed);

        var conflict = Apply(session, Skip(1001, At(100)));
        conflict.Outcome.Should().Be(OfflineSyncOutcomes.Conflict);
        conflict.Conflict!.ServerValue.Should().Be("Reached");

        var rejected = Apply(session, Skip(1003, At(100)));
        rejected.Outcome.Should().Be(OfflineSyncOutcomes.Rejected);
        rejected.ReasonCode.Should().Be(OfflineSyncReasonCodes.SessionCompleted);
    }

    [Theory]
    [InlineData(OfflineSyncRecordTypes.ItemReached)]
    [InlineData(OfflineSyncRecordTypes.ItemSkipped)]
    public void CompletedSession_AnItemOutsideTheSnapshotIsItemNotInSnapshotNotSessionCompleted(string type)
    {
        var session = CompletedSessionWith(reached: 1001, skipped: 1002);

        var result = Apply(session, Record(type, At(100), itemId: 9999));

        result.Outcome.Should().Be(OfflineSyncOutcomes.Rejected);
        result.ReasonCode.Should().Be(OfflineSyncReasonCodes.ItemNotInSnapshot);
    }

    [Fact]
    public void CompletedSession_DepartIsRejectedAndFinishIsReplayed()
    {
        var session = CompletedSessionWith(reached: 1001, skipped: 1002);

        var depart = Apply(session, Departed(At(100)));
        depart.Outcome.Should().Be(OfflineSyncOutcomes.Rejected);
        depart.ReasonCode.Should().Be(OfflineSyncReasonCodes.SessionCompleted);

        Apply(session, Finished(At(100))).Outcome.Should().Be(OfflineSyncOutcomes.Replayed);
    }

    [Fact]
    public void CompletedSession_NeverChangesStateExploringItemItemsOrHistory()
    {
        var session = CompletedSessionWith(reached: 1001, skipped: 1002);
        var fsm = session.FsmState;
        var exploring = session.ExploringItemId;
        var history = session.StateHistory.Count;
        var endedAt = session.EndedAtUtc;
        var statuses = session.Items.Select(item => item.Status).ToArray();

        foreach (var record in new[]
        {
            Gps(At(100)), Reach(1001, At(100)), Reach(1003, At(100)), Skip(1001, At(100)),
            Skip(1003, At(100)), Departed(At(100)), Finished(At(100)), Reach(9999, At(100)),
        })
        {
            Apply(session, record);
        }

        session.FsmState.Should().Be(fsm);
        session.ExploringItemId.Should().Be(exploring);
        session.StateHistory.Should().HaveCount(history);
        session.EndedAtUtc.Should().Be(endedAt);
        session.Items.Select(item => item.Status).Should().Equal(statuses);
    }

    // ---- R3: event time ----------------------------------------------------------------------

    [Fact]
    public void AnOfflineReachOnASessionPastItsExpiry_NeverStoresATimeAfterTheExpiry()
    {
        var session = CreateSession();
        Apply(session, Reach(1001, At(30)));
        var now = ExpiresAtUtc.AddHours(3);

        // Captured below the causal watermark -> ResolveEventTime would fall back to the server time.
        var result = Apply(session, Reach(1002, At(10)), now);

        result.Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        result.EffectiveAtUtc.Should().Be(ExpiresAtUtc);
        Item(session, 1002).ReachedAtUtc.Should().Be(ExpiresAtUtc);
    }

    [Fact]
    public void AFinishOnASessionPastItsExpiry_EndsNoLaterThanTheExpiry()
    {
        var session = CreateSession();
        Apply(session, Reach(1001, At(30)));

        Apply(session, Finished(At(10)), now: ExpiresAtUtc.AddHours(3));

        session.EndedAtUtc.Should().Be(ExpiresAtUtc);
    }

    // ---- helpers -----------------------------------------------------------------------------

    private static OfflineSyncApplyResult Apply(TripSession session, OfflineSyncRecordInput record, DateTimeOffset? now = null) =>
        OfflineSyncRecordApplier.Apply(session, record, now ?? NowUtc, Tolerance);

    private static DateTimeOffset At(int minutesAfterStart) => StartedAtUtc.AddMinutes(minutesAfterStart);

    private static TripSessionItem Item(TripSession session, long itemId) =>
        session.Items.Single(item => item.ItineraryItemId == itemId);

    private static OfflineSyncRecordInput Gps(DateTimeOffset capturedAt) => Record(OfflineSyncRecordTypes.GpsPoint, capturedAt);

    private static OfflineSyncRecordInput Reach(long itemId, DateTimeOffset capturedAt) =>
        Record(OfflineSyncRecordTypes.ItemReached, capturedAt, itemId);

    private static OfflineSyncRecordInput Skip(long itemId, DateTimeOffset capturedAt) =>
        Record(OfflineSyncRecordTypes.ItemSkipped, capturedAt, itemId);

    private static OfflineSyncRecordInput Departed(DateTimeOffset capturedAt) => Record(OfflineSyncRecordTypes.Departed, capturedAt);

    private static OfflineSyncRecordInput Finished(DateTimeOffset capturedAt) => Record(OfflineSyncRecordTypes.Finished, capturedAt);

    private static OfflineSyncRecordInput Record(string type, DateTimeOffset capturedAt, long? itemId = null) =>
        new(
            ClientRecordId: "r-" + Guid.NewGuid().ToString("N")[..8],
            Type: type,
            CapturedAtUtc: capturedAt,
            LocalVersion: 1,
            ItemId: itemId ?? (type is OfflineSyncRecordTypes.ItemReached or OfflineSyncRecordTypes.ItemSkipped ? 1001 : null),
            Latitude: type == OfflineSyncRecordTypes.GpsPoint ? 16.0544m : null,
            Longitude: type == OfflineSyncRecordTypes.GpsPoint ? 108.2022m : null);

    private static TripSession CompletedSessionWith(long reached, long skipped)
    {
        var session = CreateSession();
        session.SkipItem(skipped, At(5)).Should().Be(TripSessionProgressOutcome.Applied);
        session.ReachItem(reached, At(20)).Should().Be(TripSessionProgressOutcome.Applied);
        session.Finish(At(200)).Should().BeTrue();
        return session;
    }

    private static TripSession CreateSession() =>
        TripSession.Start(
            itineraryId: 91,
            requestedItineraryId: 80,
            travelerUserId: 7,
            startIdempotencyKey: Guid.Parse("11111111-1111-1111-1111-111111111111"),
            startedAtUtc: StartedAtUtc,
            expiresAtUtc: ExpiresAtUtc,
            items:
            [
                Snapshot(1001, 1),
                Snapshot(1002, 2),
                Snapshot(1003, 3),
            ]);

    private static TripSessionItem Snapshot(long itemId, int sequenceNo) =>
        TripSessionItem.Snapshot(
            itemId,
            sequenceNo,
            poiId: 10 + sequenceNo,
            "Stop " + sequenceNo,
            16.05m,
            108.20m,
            StartedAtUtc.AddHours(sequenceNo),
            StartedAtUtc.AddHours(sequenceNo).AddMinutes(90),
            isMandatory: sequenceNo == 1);
}