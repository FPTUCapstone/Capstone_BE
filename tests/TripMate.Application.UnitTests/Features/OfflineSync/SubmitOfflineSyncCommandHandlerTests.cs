using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.OfflineSync.Submit;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.OfflineSync;

public sealed class SubmitOfflineSyncCommandHandlerTests
{
    private const long TravelerId = 7;
    private const long OtherTravelerId = 8;

    private static readonly DateTimeOffset StartedAtUtc = new(2026, 10, 20, 1, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExpiresAtUtc = StartedAtUtc.AddHours(12);
    private static readonly DateTimeOffset NowUtc = StartedAtUtc.AddHours(8);
    private static readonly Guid BatchA = Guid.Parse("6f1c2a38-0d5e-4a39-9b44-1b2f6a9e0c11");
    private static readonly Guid BatchB = Guid.Parse("a7d2b6c1-2f1e-4f3a-8f10-3c5d8b9e1a22");

    // ---- happy path ---------------------------------------------------------------------------

    [Fact]
    public async Task AMixedBatch_ReturnsOneResultPerRecordInRequestOrderAndStagesEveryRow()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(db, seed.SessionId,
            Gps("g1", At(10)),
            Reach("r1", At(20), seed.ItemIds[0]),
            Skip("s1", At(30), seed.ItemIds[2]),
            Departed("d1", At(40)));

        result.IsSuccess.Should().BeTrue();
        var response = result.Value;
        response.BatchId.Should().Be(BatchA);
        response.Status.Should().Be("Completed");
        response.SyncedAtUtc.Should().Be(NowUtc);
        response.Summary.Should().BeEquivalentTo(new OfflineSyncSummary(4, 4, 0, 0, 0));
        response.Results.Select(r => (r.Index, r.ClientRecordId, r.Outcome)).Should().Equal(
            (0, "g1", OfflineSyncOutcomes.Applied),
            (1, "r1", OfflineSyncOutcomes.Applied),
            (2, "s1", OfflineSyncOutcomes.Applied),
            (3, "d1", OfflineSyncOutcomes.Applied));
        response.Session.State.Should().Be(TripSession.NavigatingState);
        (await db.OfflineSyncItems.CountAsync()).Should().Be(4);
        var batch = await db.OfflineSyncBatches.SingleAsync();
        (batch.TotalItems, batch.SuccessItems, batch.FailedItems).Should().Be((4, 4, 0));
        batch.SessionId.Should().Be(seed.SessionId);
        batch.TravelerUserId.Should().Be(TravelerId);
        batch.Status.Should().Be(OfflineSyncBatch.CompletedStatus);
    }

    [Fact]
    public async Task Records_AreAppliedInCaptureOrderRegardlessOfTheirPositionInTheRequest()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(db, seed.SessionId,
            Reach("late", At(40), seed.ItemIds[1]),
            Reach("early", At(20), seed.ItemIds[0]));

        result.Value.Results.Select(r => r.ClientRecordId).Should().Equal("late", "early");
        var stored = await LoadSessionAsync(db, seed.SessionId);
        Item(stored, seed.ItemIds[0]).ReachedAtUtc.Should().Be(At(20));
        Item(stored, seed.ItemIds[1]).ReachedAtUtc.Should().Be(At(40));
        stored.StateHistory.Select(history => history.ChangedAtUtc).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task AGpsPoint_BecomesAnOfflineCapturedLocationLogAndMovesTheCurrentPositionForwardOnly()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        await Submit(db, seed.SessionId, Gps("g1", At(30), 16.10m, 108.10m));
        await Submit(db, seed.SessionId, BatchB, Gps("g2", At(10), 16.20m, 108.20m));

        var logs = await db.TripLocationLogs.OrderBy(log => log.RecordedAtUtc).ToListAsync();
        logs.Should().HaveCount(2);
        logs.Should().OnlyContain(log => log.IsOfflineCaptured && log.SyncedAtUtc == NowUtc && log.SessionId == seed.SessionId);
        logs[0].RecordedAtUtc.Should().Be(At(10));
        logs[1].Latitude.Should().Be(16.10m);
        var stored = await LoadSessionAsync(db, seed.SessionId);
        stored.CurrentLatitude.Should().Be(16.10m);
        stored.CurrentLongitude.Should().Be(108.10m);

        await Submit(db, seed.SessionId, Guid.NewGuid(), Gps("g3", At(50), 16.30m, 108.30m));

        (await LoadSessionAsync(db, seed.SessionId)).CurrentLatitude.Should().Be(16.30m);
    }

    [Fact]
    public async Task TheNewestPointOfOneBatchWins_NotTheLastPointInTheRequest()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        await Submit(db, seed.SessionId,
            Gps("newest", At(50), 16.50m, 108.50m),
            Gps("older", At(20), 16.20m, 108.20m));

        (await LoadSessionAsync(db, seed.SessionId)).CurrentLatitude.Should().Be(16.50m);
    }

    // ---- idempotency (BR-166, R2) -------------------------------------------------------------

    [Fact]
    public async Task ResubmittingTheSameBatch_ReplaysEverythingAndNeverDoubleCounts()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var records = new[]
        {
            Gps("g1", At(10)), Reach("r1", At(20), seed.ItemIds[0]), Skip("s1", At(30), seed.ItemIds[2]),
        };
        await Submit(db, seed.SessionId, records);
        var itemRows = await db.OfflineSyncItems.CountAsync();
        var logRows = await db.TripLocationLogs.CountAsync();

        var again = await Submit(db, seed.SessionId, records);
        var third = await Submit(db, seed.SessionId, records);

        again.Value.Results.Should().OnlyContain(r => r.Outcome == OfflineSyncOutcomes.Replayed);
        third.Value.Summary.Should().BeEquivalentTo(new OfflineSyncSummary(3, 0, 3, 0, 0));
        (await db.OfflineSyncItems.CountAsync()).Should().Be(itemRows);
        (await db.TripLocationLogs.CountAsync()).Should().Be(logRows);
        var batch = await db.OfflineSyncBatches.SingleAsync();
        (batch.TotalItems, batch.SuccessItems, batch.FailedItems).Should().Be((3, 3, 0));
    }

    [Fact]
    public async Task ARecordAlreadyStoredByAnEarlierBatch_IsReplayedInALaterBatch()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        await Submit(db, seed.SessionId, Reach("r1", At(20), seed.ItemIds[0]));

        var later = await Submit(db, seed.SessionId, BatchB, Reach("r1", At(20), seed.ItemIds[0]));

        later.Value.Results.Single().Outcome.Should().Be(OfflineSyncOutcomes.Replayed);
        (await db.OfflineSyncItems.CountAsync()).Should().Be(1);
        (await db.OfflineSyncBatches.SingleAsync(batch => batch.BatchId == BatchB)).TotalItems.Should().Be(0);
    }

    [Fact]
    public async Task ARejectedRecord_IsEchoedWithItsOriginalReasonOnEveryRetry()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var checkIn = Record("p1", "CheckIn", At(10));

        var first = await Submit(db, seed.SessionId, checkIn);
        var sameBatch = await Submit(db, seed.SessionId, checkIn);
        var otherBatch = await Submit(db, seed.SessionId, BatchB, checkIn);

        foreach (var response in new[] { first.Value, sameBatch.Value, otherBatch.Value })
        {
            var only = response.Results.Single();
            only.Outcome.Should().Be(OfflineSyncOutcomes.Rejected);
            only.ReasonCode.Should().Be(OfflineSyncReasonCodes.UnsupportedRecordType);
        }

        (await db.OfflineSyncItems.CountAsync()).Should().Be(1);
        var batch = await db.OfflineSyncBatches.SingleAsync(b => b.BatchId == BatchA);
        (batch.TotalItems, batch.SuccessItems, batch.FailedItems).Should().Be((1, 0, 1));
    }

    [Fact]
    public async Task ARejectedRecordNeverBecomesAppliedOnRetryEvenIfTheCauseWentAway()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var tooEarly = Reach("r1", StartedAtUtc.AddMinutes(-30), seed.ItemIds[0]);

        var first = await Submit(db, seed.SessionId, tooEarly);
        var retry = await Submit(db, seed.SessionId, tooEarly);

        first.Value.Results.Single().ReasonCode.Should().Be(OfflineSyncReasonCodes.CapturedBeforeSessionStart);
        retry.Value.Results.Single().ReasonCode.Should().Be(OfflineSyncReasonCodes.CapturedBeforeSessionStart);
        (await LoadSessionAsync(db, seed.SessionId)).Items.Should().OnlyContain(i => i.Status == TripSessionItem.PendingStatus);
    }

    [Fact]
    public async Task ADuplicateInsideOneRequest_IsStoredOnceAndTheSecondCopyIsReplayed()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(db, seed.SessionId, Gps("g1", At(10)), Gps("g1", At(10)));

        result.Value.Results.Select(r => r.Outcome).Should().Equal(OfflineSyncOutcomes.Applied, OfflineSyncOutcomes.Replayed);
        (await db.OfflineSyncItems.CountAsync()).Should().Be(1);
        (await db.TripLocationLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ClientRecordIds_AreComparedCaseInsensitivelyLikeTheDatabaseKey()
    {
        // The unique key lives in a case-insensitive SQL Server column: "G1" and "g1" are the same record there.
        // (The lookup against rows stored by an earlier request is proven on real SQL Server in OfflineSyncSqlServerTests.)
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var first = await Submit(db, seed.SessionId, Gps("g1", At(10)), Gps("G1", At(11)));

        first.Value.Results.Select(r => r.Outcome).Should().Equal(OfflineSyncOutcomes.Applied, OfflineSyncOutcomes.Replayed);
        (await db.OfflineSyncItems.CountAsync()).Should().Be(1);
        (await db.TripLocationLogs.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ARecordWithoutAUsableClientRecordId_IsReportedByIndexAndNeverStored(string? clientRecordId)
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(db, seed.SessionId, Gps("g1", At(10)), Gps(clientRecordId, At(11)));
        var retry = await Submit(db, seed.SessionId, Gps("g1", At(10)), Gps(clientRecordId, At(11)));

        var unkeyed = result.Value.Results[1];
        unkeyed.Index.Should().Be(1);
        unkeyed.Outcome.Should().Be(OfflineSyncOutcomes.Rejected);
        unkeyed.ReasonCode.Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
        result.Value.Summary.Should().BeEquivalentTo(new OfflineSyncSummary(2, 1, 0, 0, 1));
        retry.Value.Results[1].ReasonCode.Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
        (await db.OfflineSyncItems.CountAsync()).Should().Be(1);
        var batch = await db.OfflineSyncBatches.SingleAsync();
        (batch.TotalItems, batch.FailedItems).Should().Be((1, 0));
    }

    [Fact]
    public async Task ARecordIdAlreadyUsedInAnotherSessionOfTheSameTraveler_IsRejectedNotStored()
    {
        await using var db = CreateDbContext();
        var first = await SeedAsync(db);
        var second = await SeedAsync(db, createUsers: false);
        await Submit(db, first.SessionId, Gps("g1", At(10)));

        var result = await Submit(db, second.SessionId, BatchB, Gps("g1", At(10)));

        result.Value.Results.Single().ReasonCode.Should().Be(OfflineSyncReasonCodes.ClientRecordIdReused);
        (await db.OfflineSyncItems.CountAsync()).Should().Be(1);
    }

    // ---- per-record rejections ----------------------------------------------------------------

    [Theory]
    [InlineData("CheckIn")]
    public async Task DeferredKinds_AreStoredAsRejectedOtherRowsWithTheReasonCodeOnly(string type)
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(db, seed.SessionId, Record("x1", type, At(10)));

        result.IsSuccess.Should().BeTrue();
        result.Value.Results.Single().ReasonCode.Should().Be(OfflineSyncReasonCodes.UnsupportedRecordType);
        var row = await db.OfflineSyncItems.SingleAsync();
        row.DataType.Should().Be(OfflineSyncItem.OtherDataType);
        row.SyncStatus.Should().Be(OfflineSyncItem.FailedSyncStatus);
        row.ErrorMessage.Should().Be(OfflineSyncReasonCodes.UnsupportedRecordType);
        (await db.TripLocationLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task NoteAndPhotoRecords_WithPayload_AreAppliedAndPersistedWithVersionAndTimestamp()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var note = Record("note-1", OfflineSyncRecordTypes.Note, At(10)) with { LocalVersion = 2, NoteText = "Great ocean view" };
        var photo = Record("photo-1", OfflineSyncRecordTypes.Photo, At(12)) with { LocalVersion = 3, PhotoRef = "file:///trips/photo_01.jpg" };
        var emptyNote = Record("note-bad", OfflineSyncRecordTypes.Note, At(13));

        var result = await Submit(db, seed.SessionId, note, photo, emptyNote);

        result.IsSuccess.Should().BeTrue();
        result.Value.Results[0].Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        result.Value.Results[1].Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        result.Value.Results[2].ReasonCode.Should().Be(OfflineSyncReasonCodes.IncompleteRecord);

        var persistedNote = await db.OfflineSyncItems.SingleAsync(i => i.ClientRecordId == "note-1");
        persistedNote.LocalVersion.Should().Be(2);
        persistedNote.Payload.Should().Contain("Great ocean view");

        var persistedPhoto = await db.OfflineSyncItems.SingleAsync(i => i.ClientRecordId == "photo-1");
        persistedPhoto.LocalVersion.Should().Be(3);
        persistedPhoto.Payload.Should().Contain("file:///trips/photo_01.jpg");
    }

    [Fact]
    public async Task ABadLocalVersion_RejectsOnlyThatRecordAndTheRestOfTheBatchIsApplied()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(db, seed.SessionId,
            Reach("bad", At(10), seed.ItemIds[0]) with { LocalVersion = 0 },
            Reach("good", At(20), seed.ItemIds[1]));

        result.IsSuccess.Should().BeTrue();
        result.Value.Results[0].ReasonCode.Should().Be(OfflineSyncReasonCodes.IncompleteRecord);
        result.Value.Results[1].Outcome.Should().Be(OfflineSyncOutcomes.Applied);
    }

    [Fact]
    public async Task AReachOnAnItemOutsideTheSnapshot_IsRejectedAndTheOtherRecordsContinue()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(db, seed.SessionId,
            Reach("gone", At(10), 999_999),
            Reach("ok", At(20), seed.ItemIds[0]));

        result.Value.Results[0].ReasonCode.Should().Be(OfflineSyncReasonCodes.ItemNotInSnapshot);
        result.Value.Results[1].Outcome.Should().Be(OfflineSyncOutcomes.Applied);
    }

    [Fact]
    public async Task AConflict_IsPersistedWithItsThreeValuesAndCountsAsASuccess()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        await Submit(db, seed.SessionId, Reach("r1", At(30), seed.ItemIds[0]));

        var result = await Submit(db, seed.SessionId, BatchB, Skip("s1", At(10), seed.ItemIds[0]));

        var only = result.Value.Results.Single();
        only.Outcome.Should().Be(OfflineSyncOutcomes.Conflict);
        only.Conflict!.Field.Should().Be(OfflineSyncConflictFields.ItemStatus);
        (only.Conflict.LocalValue, only.Conflict.ServerValue, only.Conflict.AppliedValue)
            .Should().Be(("Skipped", "Reached", "Reached"));
        var row = await db.OfflineSyncItems.SingleAsync(item => item.ClientRecordId == "s1");
        only.Conflict.ConflictId.Should().Be(row.Id);
        row.IsConflict.Should().BeTrue();
        var batch = await db.OfflineSyncBatches.SingleAsync(b => b.BatchId == BatchB);
        (batch.SuccessItems, batch.FailedItems).Should().Be((1, 0));
        (await LoadSessionAsync(db, seed.SessionId)).Items.Single(i => i.ItineraryItemId == seed.ItemIds[0])
            .Status.Should().Be(TripSessionItem.ReachedStatus);
    }

    // ---- session states -----------------------------------------------------------------------

    [Fact]
    public async Task OnACompletedSession_GpsIsBackfilledStateRecordsAreRejectedAndUnknownItemsAreNotInSnapshot()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        await Finish(db, seed.SessionId, At(60));

        var result = await Submit(db, seed.SessionId,
            Gps("g1", At(30)),
            Reach("r1", At(40), seed.ItemIds[1]),
            Reach("r2", At(41), 999_999),
            Finished("f1", At(50)));

        result.Value.Results.Select(r => (r.Outcome, r.ReasonCode)).Should().Equal(
            (OfflineSyncOutcomes.Applied, null),
            (OfflineSyncOutcomes.Rejected, OfflineSyncReasonCodes.SessionCompleted),
            (OfflineSyncOutcomes.Rejected, OfflineSyncReasonCodes.ItemNotInSnapshot),
            (OfflineSyncOutcomes.Replayed, null));
        var stored = await LoadSessionAsync(db, seed.SessionId);
        stored.FsmState.Should().Be(TripSession.CompletedState);
        stored.Items.Should().OnlyContain(i => i.Status == TripSessionItem.PendingStatus);
    }

    [Fact]
    public async Task AnInterruptedSession_RejectsEveryRecordIncludingGps()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        await Interrupt(db, seed.SessionId, At(60));

        var result = await Submit(db, seed.SessionId, Gps("g1", At(30)), Reach("r1", At(40), seed.ItemIds[0]));

        result.Value.Results.Should().OnlyContain(r => r.ReasonCode == OfflineSyncReasonCodes.SessionInterrupted);
        (await db.TripLocationLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ASessionStillOpenPastItsExpiry_AcceptsRecordsCapturedBeforeTheExpiryAndExpiresAfterTheBatch()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var now = ExpiresAtUtc.AddHours(3);

        var result = await Submit(db, seed.SessionId, now,
            Reach("r1", At(20), seed.ItemIds[0]),
            Gps("late", ExpiresAtUtc.AddMinutes(1)));

        result.Value.Results[0].Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        result.Value.Results[1].ReasonCode.Should().Be(OfflineSyncReasonCodes.CapturedAfterSessionEnd);
        var stored = await LoadSessionAsync(db, seed.SessionId);
        stored.FsmState.Should().Be(TripSession.CompletedState);
        stored.CompletionReason.Should().Be(TripSession.ExpiredReason);
        stored.EndedAtUtc.Should().Be(ExpiresAtUtc);
        Item(stored, seed.ItemIds[0]).ReachedAtUtc.Should().Be(At(20));
    }

    [Fact]
    public async Task AnEffectiveTimeNeverExceedsTheExpiry()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        await Submit(db, seed.SessionId, Reach("r1", At(30), seed.ItemIds[0]));

        // Captured before the causal watermark -> falls back to the (post-expiry) server clock -> capped.
        await Submit(db, seed.SessionId, BatchB, ExpiresAtUtc.AddHours(3), Reach("r2", At(10), seed.ItemIds[1]));

        var stored = await LoadSessionAsync(db, seed.SessionId);
        Item(stored, seed.ItemIds[1]).ReachedAtUtc.Should().Be(ExpiresAtUtc);
        stored.EndedAtUtc.Should().BeOnOrBefore(ExpiresAtUtc);
    }

    // ---- request-level failures ---------------------------------------------------------------

    [Fact]
    public async Task MoreRecordsThanTheLimit_FailWithTheDocumentedErrorCode()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(
            db, seed.SessionId, BatchA, NowUtc, new OfflineSyncOptions { MaxRecordsPerBatch = 2 },
            Gps("g1", At(1)), Gps("g2", At(2)), Gps("g3", At(3)));

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(OfflineSyncErrorCodes.BatchTooLarge);
        (await db.OfflineSyncBatches.CountAsync()).Should().Be(0);
        (await db.OfflineSyncItems.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ARecordCountExactlyAtTheLimit_IsAccepted()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(
            db, seed.SessionId, BatchA, NowUtc, new OfflineSyncOptions { MaxRecordsPerBatch = 2 },
            Gps("g1", At(1)), Gps("g2", At(2)));

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ABatchIdOwnedByAnotherTraveler_IsAConflictAndNothingIsStored()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var other = await SeedAsync(db, travelerId: OtherTravelerId, itineraryOwnerId: OtherTravelerId, createUsers: false);
        await Submit(db, other.SessionId, travelerId: OtherTravelerId, Gps("g1", At(1)));

        var result = await Submit(db, seed.SessionId, Gps("g9", At(2)));

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(OfflineSyncErrorCodes.BatchIdConflict);
        (await db.OfflineSyncItems.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ABatchIdAlreadyUsedForAnotherSessionOfTheSameTraveler_IsAConflict()
    {
        await using var db = CreateDbContext();
        var first = await SeedAsync(db);
        var second = await SeedAsync(db, createUsers: false);
        await Submit(db, first.SessionId, Gps("g1", At(1)));

        var result = await Submit(db, second.SessionId, Gps("g2", At(2)));

        result.ErrorCode.Should().Be(OfflineSyncErrorCodes.BatchIdConflict);
    }

    [Fact]
    public async Task AnUnknownSession_IsNotFound()
    {
        await using var db = CreateDbContext();
        await SeedAsync(db);

        var result = await Submit(db, 987_654, Gps("g1", At(1)));

        result.ErrorCode.Should().Be(NavigationErrorCodes.SessionNotFound);
    }

    [Fact]
    public async Task ASessionOfAnotherTraveler_IsAccessDenied()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await Submit(db, seed.SessionId, travelerId: OtherTravelerId, Gps("g1", At(1)));

        result.ErrorCode.Should().Be(NavigationErrorCodes.AccessDenied);
        (await db.OfflineSyncBatches.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task LosingTheItineraryAccess_IsAccessDeniedAndNothingIsStored()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db, itineraryOwnerId: OtherTravelerId, travelerId: TravelerId);

        var result = await Submit(db, seed.SessionId, Gps("g1", At(1)));

        result.ErrorCode.Should().Be(NavigationErrorCodes.AccessDenied);
        (await db.OfflineSyncBatches.CountAsync()).Should().Be(0);
        (await db.TripLocationLogs.CountAsync()).Should().Be(0);
    }

    // ---- side effects -------------------------------------------------------------------------

    [Fact]
    public async Task MarkSynced_RunsOnlyWhenAtLeastOneRecordIsApplied()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var rejectedOnly = await Submit(db, seed.SessionId, Record("n1", "Note", At(5)));
        (await LoadSessionAsync(db, seed.SessionId)).LastSyncedAtUtc.Should().BeNull();

        await Submit(db, seed.SessionId, BatchB, Reach("r1", At(20), seed.ItemIds[0]));
        (await LoadSessionAsync(db, seed.SessionId)).LastSyncedAtUtc.Should().Be(NowUtc);

        var later = NowUtc.AddHours(1);
        await Submit(db, seed.SessionId, BatchB, later, Reach("r1", At(20), seed.ItemIds[0]));
        (await LoadSessionAsync(db, seed.SessionId)).LastSyncedAtUtc.Should().Be(NowUtc);
        rejectedOnly.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ABatchOfOnlyConflictsAndReplays_DoesNotMoveLastSyncedAt()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        await Submit(db, seed.SessionId, Reach("r1", At(30), seed.ItemIds[0]));
        var firstSync = (await LoadSessionAsync(db, seed.SessionId)).LastSyncedAtUtc;

        await Submit(db, seed.SessionId, BatchB, NowUtc.AddHours(2), Skip("s1", At(10), seed.ItemIds[0]));

        (await LoadSessionAsync(db, seed.SessionId)).LastSyncedAtUtc.Should().Be(firstSync);
    }

    [Fact]
    public async Task OnlyAnAppliedReachOrSkip_RecordsABehaviourSignal()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var before = await db.RecommendationBehaviorEvents.CountAsync();

        await Submit(db, seed.SessionId, Reach("r1", At(20), seed.ItemIds[0]), Skip("s1", At(25), seed.ItemIds[1]));
        var afterApplied = await db.RecommendationBehaviorEvents.CountAsync();
        await Submit(db, seed.SessionId, Reach("r1", At(20), seed.ItemIds[0]), Skip("s1", At(25), seed.ItemIds[1]));
        await Submit(db, seed.SessionId, BatchB, Skip("s9", At(5), seed.ItemIds[0]));

        afterApplied.Should().Be(before + 2);
        (await db.RecommendationBehaviorEvents.CountAsync()).Should().Be(afterApplied);
    }

    [Fact]
    public async Task Logs_NeverContainCoordinatesOrClientRecordIds()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var logger = new CapturingLogger();

        await Submit(db, seed.SessionId, BatchA, NowUtc, null, logger,
            Gps("secret-record-id", At(10), 16.123456m, 108.654321m),
            Reach("secret-reach-id", At(20), seed.ItemIds[0]),
            Record("secret-note-id", "Note", At(30)));

        var output = string.Join('\n', logger.Messages);
        output.Should().NotContain("16.123456").And.NotContain("108.654321");
        output.Should().NotContain("secret-record-id").And.NotContain("secret-reach-id").And.NotContain("secret-note-id");
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static Task<Result<OfflineSyncResponse>> Submit(
        TestDbContext db, long sessionId, params OfflineSyncRecordInput[] records) =>
        Submit(db, sessionId, BatchA, NowUtc, null, null, TravelerId, records);

    private static Task<Result<OfflineSyncResponse>> Submit(
        TestDbContext db, long sessionId, Guid batchId, params OfflineSyncRecordInput[] records) =>
        Submit(db, sessionId, batchId, NowUtc, null, null, TravelerId, records);

    private static Task<Result<OfflineSyncResponse>> Submit(
        TestDbContext db, long sessionId, DateTimeOffset now, params OfflineSyncRecordInput[] records) =>
        Submit(db, sessionId, BatchA, now, null, null, TravelerId, records);

    private static Task<Result<OfflineSyncResponse>> Submit(
        TestDbContext db, long sessionId, Guid batchId, DateTimeOffset now, params OfflineSyncRecordInput[] records) =>
        Submit(db, sessionId, batchId, now, null, null, TravelerId, records);

    private static Task<Result<OfflineSyncResponse>> Submit(
        TestDbContext db, long sessionId, long travelerId, params OfflineSyncRecordInput[] records) =>
        Submit(db, sessionId, BatchA, NowUtc, null, null, travelerId, records);

    private static Task<Result<OfflineSyncResponse>> Submit(
        TestDbContext db, long sessionId, Guid batchId, DateTimeOffset now, OfflineSyncOptions? options,
        params OfflineSyncRecordInput[] records) =>
        Submit(db, sessionId, batchId, now, options, null, TravelerId, records);

    private static Task<Result<OfflineSyncResponse>> Submit(
        TestDbContext db, long sessionId, Guid batchId, DateTimeOffset now, OfflineSyncOptions? options,
        ILogger<SubmitOfflineSyncCommandHandler>? logger, params OfflineSyncRecordInput[] records) =>
        Submit(db, sessionId, batchId, now, options, logger, TravelerId, records);

    private static Task<Result<OfflineSyncResponse>> Submit(
        TestDbContext db,
        long sessionId,
        Guid batchId,
        DateTimeOffset now,
        OfflineSyncOptions? options,
        ILogger<SubmitOfflineSyncCommandHandler>? logger,
        long travelerId,
        OfflineSyncRecordInput[] records) =>
        new SubmitOfflineSyncCommandHandler(
            db, new ItineraryAccessService(db), new FakeDateTimeProvider { UtcNow = now }, options, null, logger)
            .Handle(
                new SubmitOfflineSyncCommand(sessionId, travelerId, batchId, "android-3f9c", records),
                CancellationToken.None);

    private static async Task Finish(TestDbContext db, long sessionId, DateTimeOffset at)
    {
        var session = await db.TripSessions.Include(s => s.Items).Include(s => s.StateHistory).SingleAsync(s => s.Id == sessionId);
        session.Finish(at);
        await db.SaveChangesAsync();
        db.ClearTrackedEntities();
    }

    private static async Task Interrupt(TestDbContext db, long sessionId, DateTimeOffset at)
    {
        var session = await db.TripSessions.Include(s => s.Items).Include(s => s.StateHistory).SingleAsync(s => s.Id == sessionId);
        session.InterruptForEmergency(at, "EmergencyStopped");
        await db.SaveChangesAsync();
        db.ClearTrackedEntities();
    }

    private static DateTimeOffset At(int minutesAfterStart) => StartedAtUtc.AddMinutes(minutesAfterStart);

    private static TripSessionItem Item(TripSession session, long itemId) =>
        session.Items.Single(item => item.ItineraryItemId == itemId);

    private static OfflineSyncRecordInput Gps(string? id, DateTimeOffset at, decimal lat = 16.0544m, decimal lon = 108.2022m) =>
        new(id, OfflineSyncRecordTypes.GpsPoint, at, 1, null, lat, lon);

    private static OfflineSyncRecordInput Reach(string id, DateTimeOffset at, long itemId) =>
        new(id, OfflineSyncRecordTypes.ItemReached, at, 1, itemId, null, null);

    private static OfflineSyncRecordInput Skip(string id, DateTimeOffset at, long itemId) =>
        new(id, OfflineSyncRecordTypes.ItemSkipped, at, 1, itemId, null, null);

    private static OfflineSyncRecordInput Departed(string id, DateTimeOffset at) =>
        new(id, OfflineSyncRecordTypes.Departed, at, 1, null, null, null);

    private static OfflineSyncRecordInput Finished(string id, DateTimeOffset at) =>
        new(id, OfflineSyncRecordTypes.Finished, at, 1, null, null, null);

    private static OfflineSyncRecordInput Record(string id, string type, DateTimeOffset at) =>
        new(id, type, at, 1, null, null, null);

    private static async Task<TripSession> LoadSessionAsync(TestDbContext db, long sessionId)
    {
        db.ClearTrackedEntities();
        return await db.TripSessions
            .AsNoTracking()
            .Include(session => session.Items)
            .Include(session => session.StateHistory)
            .SingleAsync(session => session.Id == sessionId);
    }

    private static TestDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TestDbContext(options);
    }

    private static async Task<(long SessionId, long[] ItemIds)> SeedAsync(
        TestDbContext db,
        long itineraryOwnerId = TravelerId,
        long travelerId = TravelerId,
        bool createUsers = true)
    {
        if (createUsers)
        {
            foreach (var userId in new[] { TravelerId, OtherTravelerId })
            {
                db.Users.Add(new User
                {
                    Id = userId,
                    Email = $"offline-sync-{userId}@example.com",
                    FullName = $"Offline Sync {userId}",
                    Role = UserRole.Traveler,
                    Status = AccountStatus.Active,
                    CreatedAtUtc = StartedAtUtc,
                    UpdatedAtUtc = StartedAtUtc,
                });
            }
        }

        var category = PoiCategory.Create($"Offline {Guid.NewGuid():N}", null);
        db.PoiCategories.Add(category);
        await db.SaveChangesAsync();
        var pois = Enumerable.Range(1, 3)
            .Select(index => PointOfInterest.Create(category, $"POI {index}", 16m, 108m, itineraryOwnerId, StartedAtUtc))
            .ToArray();
        db.PointsOfInterest.AddRange(pois);
        await db.SaveChangesAsync();
        var itinerary = Itinerary.CreateManual(itineraryOwnerId, "Offline", Itinerary.ActiveStatus, StartedAtUtc);
        for (var index = 0; index < pois.Length; index++)
        {
            itinerary.AddItem(ItineraryItem.CreateVisit(
                index + 1,
                pois[index].Id,
                StartedAtUtc.AddHours(index + 1),
                StartedAtUtc.AddHours(index + 2),
                index == 0,
                0m,
                "Planned",
                transportModeToNext: index == 0 ? TransportMode.Walking : TransportMode.Car));
        }

        db.Itineraries.Add(itinerary);
        await db.SaveChangesAsync();
        var items = itinerary.Items.OrderBy(item => item.SequenceNo).ToArray();
        var session = TripSession.Start(
            itinerary.Id,
            itinerary.Id,
            travelerId,
            Guid.NewGuid(),
            StartedAtUtc,
            ExpiresAtUtc,
            items.Select((item, index) => TripSessionItem.Snapshot(
                item.Id,
                item.SequenceNo,
                pois[index].Id,
                pois[index].Name,
                pois[index].Latitude,
                pois[index].Longitude,
                item.PlannedArrivalUtc!.Value,
                item.PlannedDepartureUtc!.Value,
                item.IsMandatory)));
        db.TripSessions.Add(session);
        await db.SaveChangesAsync();
        db.ClearTrackedEntities();
        return (session.Id, items.Select(item => item.Id).ToArray());
    }

    private sealed class CapturingLogger : ILogger<SubmitOfflineSyncCommandHandler>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception) + " " + string.Join(' ',
                (state as IEnumerable<KeyValuePair<string, object?>> ?? []).Select(pair => $"{pair.Key}={pair.Value}")));
    }
}