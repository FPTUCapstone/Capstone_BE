using System.Text.Json;

using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Domain;

/// <summary>UC-70: the staging inbox rows in trip.OfflineSyncBatches / trip.OfflineSyncItems.</summary>
public sealed class OfflineSyncInboxTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 10, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CapturedAtUtc = NowUtc.AddHours(-3);
    private static readonly Guid BatchGuid = Guid.Parse("6F1C2A38-0D5E-4A39-9B44-1B2F6A9E0C11");

    [Fact]
    public void Batch_Create_AssignsTheSessionNavigationAndTheScalarTraveler()
    {
        var session = CreateSession();

        var batch = OfflineSyncBatch.Create(session, travelerUserId: 7, BatchGuid, "android-3f9c", NowUtc);

        batch.Session.Should().BeSameAs(session);
        batch.TravelerUserId.Should().Be(7);
        batch.BatchId.Should().Be(BatchGuid);
        batch.DeviceId.Should().Be("android-3f9c");
        batch.Status.Should().Be(OfflineSyncBatch.PendingStatus);
        batch.CreatedAtUtc.Should().Be(NowUtc);
        batch.TotalItems.Should().Be(0);
        batch.SuccessItems.Should().Be(0);
        batch.FailedItems.Should().Be(0);
        batch.Items.Should().BeEmpty();
    }

    [Fact]
    public void Batch_Create_RejectsInvalidArguments()
    {
        var session = CreateSession();

        var noSession = () => OfflineSyncBatch.Create(null!, 7, BatchGuid, "d", NowUtc);
        var noTraveler = () => OfflineSyncBatch.Create(session, 0, BatchGuid, "d", NowUtc);
        var emptyBatch = () => OfflineSyncBatch.Create(session, 7, Guid.Empty, "d", NowUtc);
        var blankDevice = () => OfflineSyncBatch.Create(session, 7, BatchGuid, " ", NowUtc);
        var longDevice = () => OfflineSyncBatch.Create(session, 7, BatchGuid, new string('d', 151), NowUtc);
        var nonUtc = () => OfflineSyncBatch.Create(session, 7, BatchGuid, "d", NowUtc.ToOffset(TimeSpan.FromHours(7)));

        noSession.Should().Throw<ArgumentNullException>();
        noTraveler.Should().Throw<ArgumentOutOfRangeException>();
        emptyBatch.Should().Throw<ArgumentException>();
        blankDevice.Should().Throw<ArgumentException>();
        longDevice.Should().Throw<ArgumentException>();
        nonUtc.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Item_Applied_GpsPoint_IsStagedAsAGpsLogAndAttachedToTheBatch()
    {
        var batch = CreateBatch();

        var item = OfflineSyncItem.Applied(batch, Data("r-0001", "GpsPoint", itemId: null), NowUtc);

        item.Batch.Should().BeSameAs(batch);
        batch.Items.Should().ContainSingle().Which.Should().BeSameAs(item);
        item.TravelerUserId.Should().Be(7);
        item.ClientRecordId.Should().Be("r-0001");
        item.DataType.Should().Be(OfflineSyncItem.GpsLogDataType);
        item.RecordType.Should().Be("GpsPoint");
        item.Outcome.Should().Be(OfflineSyncItem.AppliedOutcome);
        item.SyncStatus.Should().Be(OfflineSyncItem.AppliedSyncStatus);
        item.ErrorMessage.Should().BeNull();
        item.ClientTimestampUtc.Should().Be(CapturedAtUtc);
        item.SyncedAtUtc.Should().Be(NowUtc);
        item.IsConflict.Should().BeFalse();
    }

    [Theory]
    [InlineData("ItemReached")]
    [InlineData("ItemSkipped")]
    [InlineData("Departed")]
    [InlineData("Finished")]
    public void Item_StateRecords_AreStagedAsTripStateChanges(string type)
    {
        var item = OfflineSyncItem.Replayed(CreateBatch(), Data("r-1", type, itemId: 1001), NowUtc);

        item.DataType.Should().Be(OfflineSyncItem.TripStateChangeDataType);
        item.Outcome.Should().Be(OfflineSyncItem.ReplayedOutcome);
        item.SyncStatus.Should().Be(OfflineSyncItem.AppliedSyncStatus);
    }

    [Fact]
    public void Item_Rejected_KeepsOnlyTheReasonCodeAndIsAFailedRow()
    {
        var item = OfflineSyncItem.Rejected(CreateBatch(), Data("r-9", "Photo", itemId: null), "unsupported_record_type", NowUtc);

        item.DataType.Should().Be(OfflineSyncItem.OtherDataType);
        item.RecordType.Should().Be("Photo");
        item.Outcome.Should().Be(OfflineSyncItem.RejectedOutcome);
        item.SyncStatus.Should().Be(OfflineSyncItem.FailedSyncStatus);
        item.ErrorMessage.Should().Be("unsupported_record_type");
    }

    [Fact]
    public void Item_Conflict_StoresTheThreeValuesAndIsReviewable()
    {
        var item = OfflineSyncItem.Conflict(
            CreateBatch(),
            Data("r-3", "ItemSkipped", itemId: 1002),
            "ItemStatus",
            localValue: "Skipped",
            serverValue: "Reached",
            appliedValue: "Reached",
            NowUtc);

        item.Outcome.Should().Be(OfflineSyncItem.ConflictOutcome);
        item.SyncStatus.Should().Be(OfflineSyncItem.AppliedSyncStatus);
        item.IsConflict.Should().BeTrue();
        item.ConflictField.Should().Be("ItemStatus");
        item.LocalValue.Should().Be("Skipped");
        item.ServerValue.Should().Be("Reached");
        item.AppliedValue.Should().Be("Reached");
        item.ResolvedAtUtc.Should().Be(NowUtc);
        item.AcknowledgedAtUtc.Should().BeNull();
    }

    [Fact]
    public void Item_Acknowledge_IsIdempotentAndKeepsTheFirstTime()
    {
        var item = ConflictItem(CreateBatch());

        item.Acknowledge(NowUtc.AddMinutes(1)).Should().BeTrue();
        item.Acknowledge(NowUtc.AddMinutes(9)).Should().BeTrue();

        item.AcknowledgedAtUtc.Should().Be(NowUtc.AddMinutes(1));
    }

    [Fact]
    public void Item_Acknowledge_IgnoresARowThatIsNotAConflict()
    {
        var item = OfflineSyncItem.Applied(CreateBatch(), Data("r-1", "GpsPoint", itemId: null), NowUtc);

        item.Acknowledge(NowUtc.AddMinutes(1)).Should().BeFalse();

        item.AcknowledgedAtUtc.Should().BeNull();
    }

    [Theory]
    [InlineData("GpsPoint", null)]
    [InlineData("ItemReached", 1001L)]
    [InlineData("Departed", null)]
    public void Item_Payload_NeverContainsCoordinates(string type, long? itemId)
    {
        var item = OfflineSyncItem.Applied(
            CreateBatch(),
            Data("r-1", type, itemId, localVersion: 2, effectiveAtUtc: CapturedAtUtc.AddMinutes(1)),
            NowUtc);

        using var json = JsonDocument.Parse(item.Payload);
        var names = json.RootElement.EnumerateObject().Select(property => property.Name).ToArray();

        names.Should().Contain("type");
        names.Should().NotContain(name => name.Contains("lat", StringComparison.OrdinalIgnoreCase)
            || name.Contains("lon", StringComparison.OrdinalIgnoreCase));
        json.RootElement.GetProperty("type").GetString().Should().Be(type);
        json.RootElement.GetProperty("localVersion").GetInt32().Should().Be(2);
        if (itemId is { } id)
        {
            json.RootElement.GetProperty("itemId").GetInt64().Should().Be(id);
        }
        else
        {
            names.Should().NotContain("itemId");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Item_Create_RejectsAnUnusableClientRecordId(string clientRecordId)
    {
        var act = () => OfflineSyncItem.Applied(CreateBatch(), Data(clientRecordId, "GpsPoint", null), NowUtc);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Item_Create_RejectsAClientRecordIdOverOneHundredCharacters()
    {
        var act = () => OfflineSyncItem.Applied(CreateBatch(), Data(new string('x', 101), "GpsPoint", null), NowUtc);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Batch_Recalculate_CountsFromTheRowsAndNeverAccumulates()
    {
        var batch = CreateBatch();
        OfflineSyncItem.Applied(batch, Data("a", "GpsPoint", null), NowUtc);
        OfflineSyncItem.Replayed(batch, Data("b", "ItemReached", 1001), NowUtc);
        ConflictItem(batch);
        OfflineSyncItem.Rejected(batch, Data("d", "Note", null), "unsupported_record_type", NowUtc);

        batch.Recalculate(NowUtc);
        batch.Recalculate(NowUtc.AddMinutes(5));
        batch.Recalculate(NowUtc.AddMinutes(9));

        batch.TotalItems.Should().Be(4);
        batch.SuccessItems.Should().Be(3);
        batch.FailedItems.Should().Be(1);
        batch.Status.Should().Be(OfflineSyncBatch.CompletedStatus);
        batch.SyncedAtUtc.Should().Be(NowUtc.AddMinutes(9));
    }

    private static OfflineSyncItem ConflictItem(OfflineSyncBatch batch) =>
        OfflineSyncItem.Conflict(
            batch,
            Data("c", "ItemSkipped", 1002),
            "ItemStatus",
            "Skipped",
            "Reached",
            "Reached",
            NowUtc);

    private static OfflineSyncItemData Data(
        string clientRecordId,
        string type,
        long? itemId,
        int? localVersion = null,
        DateTimeOffset? effectiveAtUtc = null) =>
        new(clientRecordId, type, CapturedAtUtc, localVersion, itemId, effectiveAtUtc);

    private static OfflineSyncBatch CreateBatch() =>
        OfflineSyncBatch.Create(CreateSession(), 7, BatchGuid, "android-3f9c", NowUtc);

    private static TripSession CreateSession() =>
        TripSession.Start(
            itineraryId: 91,
            requestedItineraryId: 80,
            travelerUserId: 7,
            startIdempotencyKey: Guid.Parse("11111111-1111-1111-1111-111111111111"),
            startedAtUtc: NowUtc.AddHours(-5),
            expiresAtUtc: NowUtc.AddHours(10),
            items:
            [
                TripSessionItem.Snapshot(
                    1001, 1, 12, "Stop", 16.05m, 108.20m,
                    NowUtc.AddHours(-4), NowUtc.AddHours(-3), isMandatory: true),
            ]);
}