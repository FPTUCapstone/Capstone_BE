using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.OfflineSync.Conflicts;
using TripMate.Application.Features.OfflineSync.Submit;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Navigation;

/// <summary>
/// UC-70 on real SQL Server: what the in-memory context cannot prove (unique index races, datetime2 round trips,
/// cascades, the migration's filtered index next to legacy rows).
/// </summary>
public sealed class OfflineSyncSqlServerTests
{
    private static readonly DateTimeOffset StartedAtUtc = new(2026, 10, 20, 1, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NowUtc = StartedAtUtc.AddHours(8);
    private static readonly Guid BatchA = Guid.Parse("6f1c2a38-0d5e-4a39-9b44-1b2f6a9e0c11");

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ConcurrentSubmissionsOfTheSameBatch_ApplyEachRecordExactlyOnceAndNeverFail()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedAsync(database);
        var records = Enumerable.Range(0, 20)
            .Select(i => Gps($"g{i:00}", At(10 + i), 16m + (i / 1000m), 108m))
            .ToArray();

        var responses = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => SubmitAsync(database, seed, BatchA, NowUtc, records))));

        responses.Should().OnlyContain(result => result.IsSuccess, "a lost unique-index race is retried, not surfaced");
        foreach (var clientRecordId in records.Select(record => record.ClientRecordId!))
        {
            responses
                .SelectMany(result => result.Value.Results)
                .Count(r => r.ClientRecordId == clientRecordId && r.Outcome == OfflineSyncOutcomes.Applied)
                .Should().Be(1, $"{clientRecordId} is applied by exactly one request");
        }

        await using var db = database.CreateDbContext();
        (await db.OfflineSyncItems.CountAsync()).Should().Be(20);
        (await db.TripLocationLogs.CountAsync()).Should().Be(20);
        var batch = await db.OfflineSyncBatches.SingleAsync();
        (batch.TotalItems, batch.SuccessItems, batch.FailedItems).Should().Be((20, 20, 0));
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ARetriedBatch_KeepsTheCountersAndRowsStableOnRealSql()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedAsync(database);
        var records = new[]
        {
            Gps("g1", At(10)),
            Reach("r1", At(20), seed.ItemIds[0]),
            Record("n1", "CheckIn", At(30)),
        };

        for (var attempt = 0; attempt < 5; attempt++)
        {
            (await SubmitAsync(database, seed, BatchA, NowUtc.AddSeconds(attempt), records)).IsSuccess.Should().BeTrue();
        }

        await using var db = database.CreateDbContext();
        (await db.OfflineSyncItems.CountAsync()).Should().Be(3);
        (await db.TripLocationLogs.CountAsync()).Should().Be(1);
        var batch = await db.OfflineSyncBatches.SingleAsync();
        (batch.TotalItems, batch.SuccessItems, batch.FailedItems).Should().Be((3, 2, 1));
        (await db.OfflineSyncItems.SingleAsync(item => item.ClientRecordId == "n1")).ErrorMessage
            .Should().Be(OfflineSyncReasonCodes.UnsupportedRecordType);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task AMixedBatch_PersistsEveryOutcomeAndRoundTripsTimesAtDatetime2Precision()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedAsync(database);
        var preciseReach = At(20).AddTicks(1234567);
        await SubmitAsync(database, seed, Guid.NewGuid(), NowUtc, Reach("server-reach", At(5), seed.ItemIds[1]));

        var result = await SubmitAsync(database, seed, BatchA, NowUtc.AddMinutes(1),
            Reach("r1", preciseReach, seed.ItemIds[0]),
            Skip("s1", At(6), seed.ItemIds[1]),
            Gps("g1", preciseReach, 16.054400m, 108.202200m),
            Record("p1", "Photo", At(7)));

        result.Value.Summary.Should().BeEquivalentTo(new OfflineSyncSummary(4, 2, 0, 1, 1));
        await using var db = database.CreateDbContext();
        var session = await db.TripSessions.Include(s => s.Items).SingleAsync();
        session.Items.Single(i => i.ItineraryItemId == seed.ItemIds[0]).ReachedAtUtc.Should().Be(preciseReach);
        (await db.TripLocationLogs.SingleAsync()).RecordedAtUtc.Should().Be(preciseReach);
        (await db.OfflineSyncItems.SingleAsync(i => i.ClientRecordId == "r1")).ClientTimestampUtc.Should().Be(preciseReach);
        var conflict = await db.OfflineSyncItems.SingleAsync(i => i.ClientRecordId == "s1");
        (conflict.Outcome, conflict.LocalValue, conflict.ServerValue, conflict.AppliedValue)
            .Should().Be((OfflineSyncOutcomes.Conflict, "Skipped", "Reached", "Reached"));
        (await db.OfflineSyncItems.CountAsync(i => i.TravelerUserId == seed.TravelerId)).Should().Be(5);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TheCurrentPosition_FollowsTheNewestPointAcrossBatchesOnRealSql()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedAsync(database);

        await SubmitAsync(database, seed, BatchA, NowUtc, Gps("g1", At(30), 16.100000m, 108.100000m));
        await SubmitAsync(database, seed, Guid.NewGuid(), NowUtc, Gps("g2", At(10), 16.200000m, 108.200000m));

        await using var db = database.CreateDbContext();
        var session = await db.TripSessions.SingleAsync();
        (session.CurrentLatitude, session.CurrentLongitude).Should().Be((16.100000m, 108.100000m));
        session.LastSyncedAtUtc.Should().Be(NowUtc);
        (await db.TripLocationLogs.CountAsync(log => log.IsOfflineCaptured && log.SyncedAtUtc == NowUtc)).Should().Be(2);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ASessionOpenPastItsExpiry_IsExpiredAfterTheBatchWithoutAnyTimeAfterTheExpiry()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedAsync(database);
        var expiresAtUtc = StartedAtUtc.AddDays(1);

        var result = await SubmitAsync(database, seed, BatchA, expiresAtUtc.AddHours(4),
            Reach("r1", At(20), seed.ItemIds[0]),
            Gps("late", expiresAtUtc.AddMinutes(5)));

        result.Value.Results[0].Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        result.Value.Results[1].ReasonCode.Should().Be(OfflineSyncReasonCodes.CapturedAfterSessionEnd);
        await using var db = database.CreateDbContext();
        var session = await db.TripSessions.Include(s => s.Items).SingleAsync();
        session.FsmState.Should().Be(TripSession.CompletedState);
        session.CompletionReason.Should().Be(TripSession.ExpiredReason);
        session.EndedAtUtc.Should().Be(expiresAtUtc);
        session.Items.Max(i => i.ReachedAtUtc).Should().BeOnOrBefore(session.EndedAtUtc!.Value);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task LegacyRowsWithoutATraveler_NeverCollideWithTheFilteredUniqueIndex()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedAsync(database);
        await database.ExecuteNonQueryAsync($"""
            INSERT trip.OfflineSyncBatches(user_id, device_id, batch_uuid, total_items, success_items, failed_items, status)
            VALUES ({seed.TravelerId}, N'uat-device-01', N'c2051cbc-6d79-5e3f-bc37-8094ce000001', 1, 1, 0, 'Completed');
            INSERT trip.OfflineSyncItems(batch_id, data_type, client_record_id, payload, sync_status)
            SELECT TOP (1) batch_id, 'GpsLog', N'g1', N'[]', 'Applied' FROM trip.OfflineSyncBatches;
            """);

        var result = await SubmitAsync(database, seed, BatchA, NowUtc, Gps("g1", At(10)));

        result.Value.Results.Single().Outcome.Should().Be(OfflineSyncOutcomes.Applied);
        await using var db = database.CreateDbContext();
        (await db.OfflineSyncItems.CountAsync(item => item.ClientRecordId == "g1")).Should().Be(2);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task AClientRecordIdDifferingOnlyByCase_IsTheSameRecordLikeTheCaseInsensitiveKey()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedAsync(database);
        await SubmitAsync(database, seed, BatchA, NowUtc, Gps("g1", At(10)));

        var later = await SubmitAsync(database, seed, Guid.NewGuid(), NowUtc, Gps("G1", At(10)));

        later.IsSuccess.Should().BeTrue();
        later.Value.Results.Single().Outcome.Should().Be(OfflineSyncOutcomes.Replayed);
        await using var db = database.CreateDbContext();
        (await db.OfflineSyncItems.CountAsync()).Should().Be(1);
        (await db.TripLocationLogs.CountAsync()).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task DeletingTheSession_CascadesToItsBatchesItemsAndLocationLogs()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedAsync(database);
        await SubmitAsync(database, seed, BatchA, NowUtc, Gps("g1", At(10)), Reach("r1", At(20), seed.ItemIds[0]));

        await database.ExecuteNonQueryAsync($"DELETE FROM trip.TripSessions WHERE session_id = {seed.SessionId};");

        await using var db = database.CreateDbContext();
        (await db.OfflineSyncBatches.CountAsync()).Should().Be(0);
        (await db.OfflineSyncItems.CountAsync()).Should().Be(0);
        (await db.TripLocationLogs.CountAsync()).Should().Be(0);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ConflictEntries_CanBeListedAndAcknowledgedOnRealSql()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedAsync(database);
        await SubmitAsync(database, seed, Guid.NewGuid(), NowUtc, Reach("server", At(30), seed.ItemIds[0]));
        await SubmitAsync(database, seed, BatchA, NowUtc, Skip("s1", At(10), seed.ItemIds[0]));

        await using var listContext = database.CreateDbContext();
        var list = await new ListOfflineSyncConflictsQueryHandler(listContext).Handle(
            new ListOfflineSyncConflictsQuery(seed.SessionId, seed.TravelerId, false), CancellationToken.None);
        var entry = list.Value.Should().ContainSingle().Which;
        entry.ItemId.Should().Be(seed.ItemIds[0]);

        await using var ackContext = database.CreateDbContext();
        var ack = await new AcknowledgeOfflineSyncConflictCommandHandler(ackContext, new FixedClock(NowUtc)).Handle(
            new AcknowledgeOfflineSyncConflictCommand(seed.SessionId, entry.ConflictId, seed.TravelerId), CancellationToken.None);
        ack.IsSuccess.Should().BeTrue();

        await using var again = database.CreateDbContext();
        (await new ListOfflineSyncConflictsQueryHandler(again).Handle(
            new ListOfflineSyncConflictsQuery(seed.SessionId, seed.TravelerId, false), CancellationToken.None))
            .Value.Should().BeEmpty();
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static async Task<Result<OfflineSyncResponse>> SubmitAsync(
        SqlServerTestDatabase database,
        SeedResult seed,
        Guid batchId,
        DateTimeOffset now,
        params OfflineSyncRecordInput[] records)
    {
        await using var context = database.CreateDbContext();
        return await new SubmitOfflineSyncCommandHandler(
            context,
            new ItineraryAccessService(context),
            new FixedClock(now),
            null,
            null,
            NullLogger<SubmitOfflineSyncCommandHandler>.Instance).Handle(
            new SubmitOfflineSyncCommand(seed.SessionId, seed.TravelerId, batchId, "android-3f9c", records),
            CancellationToken.None);
    }

    private static DateTimeOffset At(int minutesAfterStart) => StartedAtUtc.AddMinutes(minutesAfterStart);

    private static OfflineSyncRecordInput Gps(string id, DateTimeOffset at, decimal lat = 16.0544m, decimal lon = 108.2022m) =>
        new(id, OfflineSyncRecordTypes.GpsPoint, at, 1, null, lat, lon);

    private static OfflineSyncRecordInput Reach(string id, DateTimeOffset at, long itemId) =>
        new(id, OfflineSyncRecordTypes.ItemReached, at, 1, itemId, null, null);

    private static OfflineSyncRecordInput Skip(string id, DateTimeOffset at, long itemId) =>
        new(id, OfflineSyncRecordTypes.ItemSkipped, at, 1, itemId, null, null);

    private static OfflineSyncRecordInput Record(string id, string type, DateTimeOffset at) =>
        new(id, type, at, 1, null, null, null);

    private static async Task<SeedResult> SeedAsync(SqlServerTestDatabase database)
    {
        await using var db = database.CreateDbContext();
        var user = new User
        {
            Email = $"uc70-{Guid.NewGuid():N}@example.com",
            FullName = "UC-70 SQL Traveler",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            CreatedAtUtc = StartedAtUtc,
            UpdatedAtUtc = StartedAtUtc,
        };
        db.Users.Add(user);
        var category = PoiCategory.Create($"UC70-{Guid.NewGuid():N}", null);
        db.PoiCategories.Add(category);
        await db.SaveChangesAsync();
        var pois = Enumerable.Range(1, 3)
            .Select(index => PointOfInterest.Create(
                category, $"SQL Offline POI {index}", 16.0611m + (index * 0.001m), 108.2276m + (index * 0.001m),
                user.Id, StartedAtUtc))
            .ToArray();
        db.PointsOfInterest.AddRange(pois);
        await db.SaveChangesAsync();
        var itinerary = Itinerary.CreateManual(user.Id, "SQL Offline", Itinerary.ActiveStatus, StartedAtUtc);
        for (var index = 0; index < pois.Length; index++)
        {
            itinerary.AddItem(ItineraryItem.CreateVisit(
                index + 1, pois[index].Id, StartedAtUtc.AddHours(index + 1), StartedAtUtc.AddHours(index + 2),
                index == 0, 0m, "Required"));
        }

        db.Itineraries.Add(itinerary);
        await db.SaveChangesAsync();
        var items = itinerary.Items.OrderBy(item => item.SequenceNo).ToArray();
        var session = TripSession.Start(
            itinerary.Id,
            itinerary.Id,
            user.Id,
            Guid.NewGuid(),
            StartedAtUtc,
            StartedAtUtc.AddDays(1),
            items.Select((item, index) => TripSessionItem.Snapshot(
                item.Id, item.SequenceNo, pois[index].Id, pois[index].Name, pois[index].Latitude, pois[index].Longitude,
                item.PlannedArrivalUtc!.Value, item.PlannedDepartureUtc!.Value, item.IsMandatory)));
        db.TripSessions.Add(session);
        await db.SaveChangesAsync();
        return new SeedResult(user.Id, items.Select(item => item.Id).ToArray(), session.Id);
    }

    private sealed record SeedResult(long TravelerId, IReadOnlyList<long> ItemIds, long SessionId);

    private sealed class FixedClock(DateTimeOffset utcNow) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }
}