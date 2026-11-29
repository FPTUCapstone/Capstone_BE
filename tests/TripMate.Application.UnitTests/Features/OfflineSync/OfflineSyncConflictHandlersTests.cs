using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.OfflineSync.Conflicts;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.OfflineSync;

public sealed class OfflineSyncConflictHandlersTests
{
    private const long TravelerId = 7;
    private const long OtherTravelerId = 8;

    private static readonly DateTimeOffset StartedAtUtc = new(2026, 10, 20, 1, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NowUtc = StartedAtUtc.AddHours(8);

    [Fact]
    public async Task List_ReturnsOnlyTheUnacknowledgedConflictsOfTheSessionOrderedByCaptureTime()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var rows = await AddBatchAsync(db, seed.SessionId, TravelerId, Guid.NewGuid(),
            Conflict("c-late", 1002, StartedAtUtc.AddMinutes(50)),
            Conflict("c-early", 1001, StartedAtUtc.AddMinutes(10)),
            Applied("a-1"),
            Rejected("x-1"));

        var result = await List(db, seed.SessionId);

        result.IsSuccess.Should().BeTrue();
        result.Value.Select(entry => entry.ClientRecordId).Should().Equal("c-early", "c-late");
        var first = result.Value[0];
        first.ConflictId.Should().Be(rows["c-early"]);
        first.Type.Should().Be(OfflineSyncRecordTypes.ItemSkipped);
        first.ItemId.Should().Be(1001);
        first.Field.Should().Be(OfflineSyncConflictFields.ItemStatus);
        (first.LocalValue, first.ServerValue, first.AppliedValue).Should().Be(("Skipped", "Reached", "Reached"));
        first.CapturedAtUtc.Should().Be(StartedAtUtc.AddMinutes(10));
        first.ResolvedAtUtc.Should().Be(NowUtc);
        first.AcknowledgedAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task List_HidesAcknowledgedConflictsByDefaultAndShowsThemWhenAsked()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var rows = await AddBatchAsync(db, seed.SessionId, TravelerId, Guid.NewGuid(),
            Conflict("c-1", 1001, StartedAtUtc.AddMinutes(10)),
            Conflict("c-2", 1002, StartedAtUtc.AddMinutes(20)));
        (await Acknowledge(db, seed.SessionId, rows["c-1"])).IsSuccess.Should().BeTrue();

        var hidden = await List(db, seed.SessionId);
        var all = await List(db, seed.SessionId, includeAcknowledged: true);

        hidden.Value.Select(entry => entry.ClientRecordId).Should().Equal("c-2");
        all.Value.Select(entry => entry.ClientRecordId).Should().Equal("c-1", "c-2");
        all.Value[0].AcknowledgedAtUtc.Should().Be(NowUtc);
    }

    [Fact]
    public async Task List_NeverIncludesConflictsOfAnotherSessionOrAnotherTraveler()
    {
        await using var db = CreateDbContext();
        var first = await SeedAsync(db);
        var second = await SeedAsync(db, createUsers: false);
        await AddBatchAsync(db, first.SessionId, TravelerId, Guid.NewGuid(), Conflict("mine", 1001, StartedAtUtc.AddMinutes(10)));
        await AddBatchAsync(db, second.SessionId, TravelerId, Guid.NewGuid(), Conflict("other-session", 1001, StartedAtUtc.AddMinutes(10)));

        var result = await List(db, first.SessionId);

        result.Value.Select(entry => entry.ClientRecordId).Should().Equal("mine");
    }

    [Fact]
    public async Task List_OfAnotherTravelersSession_IsAccessDenied()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);

        var result = await List(db, seed.SessionId, travelerId: OtherTravelerId);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(NavigationErrorCodes.AccessDenied);
    }

    [Fact]
    public async Task List_OfAnUnknownSession_IsNotFound()
    {
        await using var db = CreateDbContext();
        await SeedAsync(db);

        (await List(db, 987_654)).ErrorCode.Should().Be(NavigationErrorCodes.SessionNotFound);
    }

    [Fact]
    public async Task Acknowledge_StampsTheConflictAndIsIdempotentKeepingTheFirstTime()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var rows = await AddBatchAsync(db, seed.SessionId, TravelerId, Guid.NewGuid(), Conflict("c-1", 1001, StartedAtUtc.AddMinutes(10)));

        (await Acknowledge(db, seed.SessionId, rows["c-1"], NowUtc)).IsSuccess.Should().BeTrue();
        (await Acknowledge(db, seed.SessionId, rows["c-1"], NowUtc.AddHours(2))).IsSuccess.Should().BeTrue();

        var row = await db.OfflineSyncItems.AsNoTracking().SingleAsync(item => item.Id == rows["c-1"]);
        row.AcknowledgedAtUtc.Should().Be(NowUtc);
    }

    [Fact]
    public async Task Acknowledge_AConflictOfAnotherTravelerOrAnotherSession_IsNotFound()
    {
        await using var db = CreateDbContext();
        var first = await SeedAsync(db);
        var second = await SeedAsync(db, createUsers: false);
        var rows = await AddBatchAsync(db, second.SessionId, TravelerId, Guid.NewGuid(), Conflict("c-1", 1001, StartedAtUtc.AddMinutes(10)));

        var wrongSession = await Acknowledge(db, first.SessionId, rows["c-1"]);

        wrongSession.ErrorCode.Should().Be(OfflineSyncErrorCodes.ConflictNotFound);
        (await db.OfflineSyncItems.AsNoTracking().SingleAsync()).AcknowledgedAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task Acknowledge_ARowThatIsNotAConflict_IsNotFound()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var rows = await AddBatchAsync(db, seed.SessionId, TravelerId, Guid.NewGuid(), Applied("a-1"), Rejected("x-1"));

        (await Acknowledge(db, seed.SessionId, rows["a-1"])).ErrorCode.Should().Be(OfflineSyncErrorCodes.ConflictNotFound);
        (await Acknowledge(db, seed.SessionId, rows["x-1"])).ErrorCode.Should().Be(OfflineSyncErrorCodes.ConflictNotFound);
        (await Acknowledge(db, seed.SessionId, 987_654)).ErrorCode.Should().Be(OfflineSyncErrorCodes.ConflictNotFound);
    }

    [Fact]
    public async Task Acknowledge_OnAnotherTravelersSession_IsAccessDenied()
    {
        await using var db = CreateDbContext();
        var seed = await SeedAsync(db);
        var rows = await AddBatchAsync(db, seed.SessionId, TravelerId, Guid.NewGuid(), Conflict("c-1", 1001, StartedAtUtc.AddMinutes(10)));

        var result = await Acknowledge(db, seed.SessionId, rows["c-1"], travelerId: OtherTravelerId);

        result.ErrorCode.Should().Be(NavigationErrorCodes.AccessDenied);
        (await db.OfflineSyncItems.AsNoTracking().SingleAsync()).AcknowledgedAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task Acknowledge_OnAnUnknownSession_IsNotFound()
    {
        await using var db = CreateDbContext();
        await SeedAsync(db);

        (await Acknowledge(db, 987_654, 1)).ErrorCode.Should().Be(NavigationErrorCodes.SessionNotFound);
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static Task<TripMate.Application.Common.Models.Result<IReadOnlyList<OfflineSyncConflictEntry>>> List(
        TestDbContext db, long sessionId, bool includeAcknowledged = false, long travelerId = TravelerId) =>
        new ListOfflineSyncConflictsQueryHandler(db).Handle(
            new ListOfflineSyncConflictsQuery(sessionId, travelerId, includeAcknowledged), CancellationToken.None);

    private static Task<TripMate.Application.Common.Models.Result> Acknowledge(
        TestDbContext db, long sessionId, long conflictId, DateTimeOffset? now = null, long travelerId = TravelerId) =>
        new AcknowledgeOfflineSyncConflictCommandHandler(db, new FakeDateTimeProvider { UtcNow = now ?? NowUtc }).Handle(
            new AcknowledgeOfflineSyncConflictCommand(sessionId, conflictId, travelerId), CancellationToken.None);

    private sealed record RowSpec(string ClientRecordId, string Kind, long? ItemId, DateTimeOffset CapturedAtUtc);

    private static RowSpec Conflict(string id, long itemId, DateTimeOffset capturedAt) =>
        new(id, "Conflict", itemId, capturedAt);

    private static RowSpec Applied(string id) => new(id, "Applied", null, StartedAtUtc.AddMinutes(5));

    private static RowSpec Rejected(string id) => new(id, "Rejected", null, StartedAtUtc.AddMinutes(5));

    private static async Task<Dictionary<string, long>> AddBatchAsync(
        TestDbContext db, long sessionId, long travelerId, Guid batchId, params RowSpec[] rows)
    {
        var session = await db.TripSessions.SingleAsync(candidate => candidate.Id == sessionId);
        var batch = OfflineSyncBatch.Create(session, travelerId, batchId, "android-3f9c", NowUtc);
        foreach (var row in rows)
        {
            switch (row.Kind)
            {
                case "Conflict":
                    OfflineSyncItem.Conflict(
                        batch,
                        new OfflineSyncItemData(row.ClientRecordId, OfflineSyncRecordTypes.ItemSkipped, row.CapturedAtUtc, 1, row.ItemId, null),
                        OfflineSyncConflictFields.ItemStatus, "Skipped", "Reached", "Reached", NowUtc);
                    break;
                case "Applied":
                    OfflineSyncItem.Applied(
                        batch,
                        new OfflineSyncItemData(row.ClientRecordId, OfflineSyncRecordTypes.GpsPoint, row.CapturedAtUtc, 1, null, null),
                        NowUtc);
                    break;
                default:
                    OfflineSyncItem.Rejected(
                        batch,
                        new OfflineSyncItemData(row.ClientRecordId, "Note", row.CapturedAtUtc, 1, null, null),
                        OfflineSyncReasonCodes.UnsupportedRecordType, NowUtc);
                    break;
            }
        }

        batch.Recalculate(NowUtc);
        db.OfflineSyncBatches.Add(batch);
        await db.SaveChangesAsync();
        db.ClearTrackedEntities();
        return await db.OfflineSyncItems.AsNoTracking()
            .Where(item => item.Batch.BatchId == batchId)
            .ToDictionaryAsync(item => item.ClientRecordId!, item => item.Id);
    }

    private static TestDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TestDbContext(options);
    }

    private static async Task<(long SessionId, long[] ItemIds)> SeedAsync(TestDbContext db, bool createUsers = true)
    {
        if (createUsers)
        {
            foreach (var userId in new[] { TravelerId, OtherTravelerId })
            {
                db.Users.Add(new User
                {
                    Id = userId,
                    Email = $"offline-conflict-{userId}@example.com",
                    FullName = $"Offline Conflict {userId}",
                    Role = UserRole.Traveler,
                    Status = AccountStatus.Active,
                    CreatedAtUtc = StartedAtUtc,
                    UpdatedAtUtc = StartedAtUtc,
                });
            }
        }

        var category = PoiCategory.Create($"Conflict {Guid.NewGuid():N}", null);
        db.PoiCategories.Add(category);
        await db.SaveChangesAsync();
        var pois = Enumerable.Range(1, 2)
            .Select(index => PointOfInterest.Create(category, $"POI {index}", 16m, 108m, TravelerId, StartedAtUtc))
            .ToArray();
        db.PointsOfInterest.AddRange(pois);
        await db.SaveChangesAsync();
        var itinerary = Itinerary.CreateManual(TravelerId, "Conflict", Itinerary.ActiveStatus, StartedAtUtc);
        for (var index = 0; index < pois.Length; index++)
        {
            itinerary.AddItem(ItineraryItem.CreateVisit(
                index + 1, pois[index].Id, StartedAtUtc.AddHours(index + 1), StartedAtUtc.AddHours(index + 2),
                index == 0, 0m, "Planned", transportModeToNext: TransportMode.Walking));
        }

        db.Itineraries.Add(itinerary);
        await db.SaveChangesAsync();
        var items = itinerary.Items.OrderBy(item => item.SequenceNo).ToArray();
        var session = TripSession.Start(
            itinerary.Id, itinerary.Id, TravelerId, Guid.NewGuid(), StartedAtUtc, StartedAtUtc.AddHours(12),
            items.Select((item, index) => TripSessionItem.Snapshot(
                item.Id, item.SequenceNo, pois[index].Id, pois[index].Name, pois[index].Latitude, pois[index].Longitude,
                item.PlannedArrivalUtc!.Value, item.PlannedDepartureUtc!.Value, item.IsMandatory)));
        db.TripSessions.Add(session);
        await db.SaveChangesAsync();
        db.ClearTrackedEntities();
        return (session.Id, items.Select(item => item.Id).ToArray());
    }
}