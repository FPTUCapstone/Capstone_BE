using System.Data.Common;
using System.Text.Json;
using System.Text.RegularExpressions;

using FluentAssertions;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Guide;
using TripMate.Application.Features.PointsOfInterest.Update;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

using Xunit.Abstractions;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

/// <summary>
/// UC-52 Update POI against a real SQL Server: child-row reconciliation (composite keys), the
/// same-transaction audit row, and serialization through the per-POI application lock.
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class UpdatePoiSqlServerTests(ITestOutputHelper output)
{
    private const string RejectPoiUpdateAuditConstraintName = "CK_Test_NoPoiUpdate";
    private const decimal SeedLatitude = 11.941755m;
    private const decimal SeedLongitude = 108.438278m;
    private const string SeedAddress = "Da Lat, Lam Dong";
    private const string SeedDescription = "UC-52 SQL Server seed description";
    private static readonly DateTimeOffset SeedTime = new(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FirstUpdateTime = SeedTime.AddHours(1);
    private static readonly DateTimeOffset SecondUpdateTime = SeedTime.AddHours(2);
    private static readonly DateTimeOffset ThirdUpdateTime = SeedTime.AddHours(3);
    private static readonly TimeOnly SeedOpen = new(8, 0);
    private static readonly TimeOnly SeedClose = new(17, 0);
    private static readonly byte[] SeedDays = [0, 1, 2];

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Guide_ConcurrentPublishHasOneWinner_AndFailedAuditPreservesPreviousPublication()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedReferencesAsync(database);
        var id = await SeedPoiAsync(database, seed, "Guide race", SeedDays, [seed.TagIds[0]]);
        async Task<Result<GuideState>> Execute(PoiGuideCommand command)
        {
            await using var context = database.CreateDbContext();
            var handler = new PoiGuideCommandHandler(context, new TestCurrentUserService(seed.AdminId),
                new TestDateTimeProvider(FirstUpdateTime), new SqlServerPoiDeactivationLock(context));
            return await handler.Handle(command, default);
        }

        var save = new PoiGuideCommand(id, GuideAction.Save, SeedTime, null,
            Payload: new PoiGuidePayload(1, ["Walk"]),
            Evidence: [new("highlights[0]", "https://example.org/path", "Office", SeedTime, SeedTime.AddDays(10))]);
        var draft = (await Execute(save)).Value!;
        var publish = new PoiGuideCommand(id, GuideAction.Publish, SeedTime, draft.ExpectedVersion, draft.Draft!.RevisionId);
        var results = await Task.WhenAll(Execute(publish), Execute(publish));
        results.Single(r => r.IsFailure).ErrorCode.Should().Be(PoiErrorCodes.StaleVersion);
        var winner = results.Single(r => r.IsSuccess).Value!;
        var next = (await Execute(save with { ExpectedVersion = winner.ExpectedVersion })).Value!;
        await database.ExecuteNonQueryAsync($"""
            ALTER TABLE dbo.AuditLogs WITH NOCHECK ADD CONSTRAINT CK_GuideTest
            CHECK (action_type <> '{AuditActionTypes.PoiUpdate}');
            """);
        Func<Task> fail = () => Execute(publish with
        {
            ExpectedVersion = next.ExpectedVersion,
            RevisionId = next.Draft!.RevisionId
        });
        await fail.Should().ThrowAsync<DbUpdateException>();
        await using var read = database.CreateDbContext();
        var rows = await read.PoiGuideRevisions.Where(r => r.PoiId == id).OrderBy(r => r.VersionNo).ToListAsync();
        rows.Select(r => r.Status).Should().Equal("Published", "Draft");
        (await read.PointsOfInterest.SingleAsync(p => p.Id == id)).UpdatedAtUtc.Should().Be(SeedTime);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Handle_ReplacesOpeningHoursAndTagsInPlace()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedReferencesAsync(database);
        var (tagA, tagB, tagC) = (seed.TagIds[0], seed.TagIds[1], seed.TagIds[2]);
        var poiId = await SeedPoiAsync(database, seed, "UC-52 Reconcile POI", SeedDays, [tagA, tagB]);
        var baseCommand = BaseCommand(poiId, seed, "UC-52 Reconcile POI", [tagA, tagB]);

        // Update 1: day 1 kept with new times, day 0 removed, day 2 kept, day 3 added; tags keep A,
        // remove B, add C.
        var sqlCapture = new TestCommandCounterInterceptor();
        var first = await UpdateAsync(
            database,
            seed.StaffId,
            FirstUpdateTime,
            baseCommand with
            {
                OpeningHours =
                [
                    new CreatePoiOpeningHourInput(1, new TimeOnly(9, 30), new TimeOnly(18, 0), false),
                    new CreatePoiOpeningHourInput(2, SeedOpen, SeedClose, false),
                    new CreatePoiOpeningHourInput(3, null, null, true),
                ],
                TagIds = [tagA, tagC],
            },
            sqlCapture);

        first.IsSuccess.Should().BeTrue(Describe(first));
        first.Value.ChangedFields.Should().Equal(
            PoiMasterDataFields.OpeningHours, PoiMasterDataFields.TagIds);
        (await ReadOpeningHourRowsAsync(database, poiId)).Should().Equal(
            "1|09:30|18:00|open",
            "2|08:00|17:00|open",
            "3|null|null|closed");
        (await ReadTagIdsAsync(database, poiId)).Should().Equal(tagA, tagC);
        (await CountAsync(database, "catalog.POIOpeningHours", poiId, "day_of_week = 0"))
            .Should().Be(0, "the removed day 0 row must be deleted, not left orphaned");
        (await CountAsync(database, "catalog.POITagMap", poiId, $"tag_id = {tagB}"))
            .Should().Be(0, "the removed tag B mapping must be deleted, not left orphaned");
        (await ReadPoiRowAsync(database, poiId))["updated_at"].Should().Be(FirstUpdateTime.UtcDateTime);

        // EF must reconcile by key: one DELETE for day 0, an in-place UPDATE for day 1 and one
        // INSERT for day 3 (never a delete and re-insert of a kept key).
        var savedSql = string.Join("\n", sqlCapture.CommandTexts);
        output.WriteLine("Update 1 SQL sent by EF:\n" + savedSql);
        CountOccurrences(savedSql, "DELETE FROM [catalog].[POIOpeningHours]").Should().Be(1);
        CountOccurrences(savedSql, "UPDATE [catalog].[POIOpeningHours]").Should().Be(1);
        CountOccurrences(savedSql, "INSERT INTO [catalog].[POIOpeningHours]").Should().Be(1);
        CountOccurrences(savedSql, "DELETE FROM [catalog].[POITagMap]").Should().Be(1);
        CountOccurrences(savedSql, "INSERT INTO [catalog].[POITagMap]").Should().Be(1);

        // Update 2: clear both collections.
        var second = await UpdateAsync(
            database,
            seed.StaffId,
            SecondUpdateTime,
            baseCommand with { OpeningHours = [], TagIds = [], ExpectedUpdatedAtUtc = FirstUpdateTime });

        second.IsSuccess.Should().BeTrue(Describe(second));
        second.Value.ChangedFields.Should().Equal(
            PoiMasterDataFields.OpeningHours, PoiMasterDataFields.TagIds);
        (await CountAsync(database, "catalog.POIOpeningHours", poiId)).Should().Be(0);
        (await CountAsync(database, "catalog.POITagMap", poiId)).Should().Be(0);

        // Update 3: re-add every key deleted by updates 1 and 2 (days 0-3, tags A, B, C).
        var third = await UpdateAsync(
            database,
            seed.StaffId,
            ThirdUpdateTime,
            baseCommand with
            {
                OpeningHours =
                [
                    new CreatePoiOpeningHourInput(0, SeedOpen, SeedClose, false),
                    new CreatePoiOpeningHourInput(1, SeedOpen, SeedClose, false),
                    new CreatePoiOpeningHourInput(2, SeedOpen, SeedClose, false),
                    new CreatePoiOpeningHourInput(3, null, null, true),
                ],
                TagIds = [tagC, tagB, tagA],
                ExpectedUpdatedAtUtc = SecondUpdateTime,
            });

        third.IsSuccess.Should().BeTrue(Describe(third));
        (await ReadOpeningHourRowsAsync(database, poiId)).Should().Equal(
            "0|08:00|17:00|open",
            "1|08:00|17:00|open",
            "2|08:00|17:00|open",
            "3|null|null|closed");
        (await ReadTagIdsAsync(database, poiId)).Should().Equal(tagA, tagB, tagC);
        (await CountAuditRowsAsync(database, poiId, AuditActionTypes.PoiUpdate)).Should().Be(3);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Handle_PersistsAuditRowInSameTransaction()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedReferencesAsync(database);
        var poiId = await SeedPoiAsync(database, seed, "UC-52 Audit POI", SeedDays, [seed.TagIds[0]]);
        var command = BaseCommand(poiId, seed, "UC-52 Audit POI", [seed.TagIds[0]]) with
        {
            Name = "  UC-52 Audit POI Renamed  ",
            Description = "Updated description",
            HasShelter = true,
        };

        var result = await UpdateAsync(database, seed.StaffId, FirstUpdateTime, command);

        result.IsSuccess.Should().BeTrue(Describe(result));
        result.Value.ChangedFields.Should().Equal(
            PoiMasterDataFields.Description, PoiMasterDataFields.HasShelter, PoiMasterDataFields.Name);

        var audits = await QueryAsync(
            database,
            """
            SELECT actor_user_id, action_type, affected_entity, affected_entity_id,
                   before_data, after_data, result, reason, created_at
            FROM dbo.AuditLogs
            WHERE action_type = @actionType
               OR (affected_entity = @entity AND affected_entity_id = @poiId);
            """,
            ReadRow,
            ("@actionType", AuditActionTypes.PoiUpdate),
            ("@entity", AuditEntityTypes.PointOfInterest),
            ("@poiId", poiId));
        audits.Should().ContainSingle();
        var audit = audits[0];
        audit["actor_user_id"].Should().Be(seed.StaffId);
        audit["action_type"].Should().Be(AuditActionTypes.PoiUpdate);
        audit["affected_entity"].Should().Be(AuditEntityTypes.PointOfInterest);
        audit["affected_entity_id"].Should().Be(poiId);
        audit["result"].Should().Be("Success");
        audit["reason"].Should().BeNull();
        audit["created_at"].Should().Be(FirstUpdateTime.UtcDateTime);

        using var afterData = JsonDocument.Parse((string)audit["after_data"]!);
        afterData.RootElement.GetProperty("changedFields").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Equal("description", "hasShelter", "name");
        var afterChanges = afterData.RootElement.GetProperty("changes");
        afterChanges.EnumerateObject().Select(property => property.Name)
            .Should().BeEquivalentTo("description", "hasShelter", "name");
        afterChanges.GetProperty("name").GetString().Should().Be("UC-52 Audit POI Renamed");
        afterChanges.GetProperty("description").GetString().Should().Be("Updated description");
        afterChanges.GetProperty("hasShelter").GetBoolean().Should().BeTrue();
        afterData.RootElement.GetProperty("acknowledgedReferences").ValueKind
            .Should().Be(JsonValueKind.Null);

        using var beforeData = JsonDocument.Parse((string)audit["before_data"]!);
        var beforeChanges = beforeData.RootElement.GetProperty("changes");
        beforeChanges.GetProperty("name").GetString().Should().Be("UC-52 Audit POI");
        beforeChanges.GetProperty("description").GetString().Should().Be(SeedDescription);
        beforeChanges.GetProperty("hasShelter").GetBoolean().Should().BeFalse();

        var poi = await ReadPoiRowAsync(database, poiId);
        poi["name"].Should().Be("UC-52 Audit POI Renamed");
        poi["updated_at"].Should().Be(audit["created_at"]);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Handle_WhenAuditSaveFails_RollsBackPoiChange()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedReferencesAsync(database);
        var poiId = await SeedPoiAsync(
            database, seed, "UC-52 Rollback POI", SeedDays, [seed.TagIds[0], seed.TagIds[1]]);
        var poiBefore = await ReadPoiRowAsync(database, poiId);
        var hoursBefore = await ReadOpeningHourRowsAsync(database, poiId);
        var tagsBefore = await ReadTagIdsAsync(database, poiId);

        await database.ExecuteNonQueryAsync($"""
            ALTER TABLE dbo.AuditLogs
            ADD CONSTRAINT [{RejectPoiUpdateAuditConstraintName}]
            CHECK (action_type <> '{AuditActionTypes.PoiUpdate}');
            """);

        var command = BaseCommand(poiId, seed, "UC-52 Rollback POI", [seed.TagIds[0], seed.TagIds[1]]) with
        {
            Name = "UC-52 Rollback POI Renamed",
            OpeningHours = [new CreatePoiOpeningHourInput(4, new TimeOnly(10, 0), new TimeOnly(12, 0), false)],
            TagIds = [seed.TagIds[2]],
        };
        var action = () => UpdateAsync(database, seed.StaffId, FirstUpdateTime, command);

        var exception = await action.Should().ThrowAsync<DbUpdateException>();
        var sqlException = exception.Which.InnerException.Should().BeOfType<SqlException>().Subject;
        sqlException.Number.Should().Be(547);
        sqlException.Message.Should().Contain(RejectPoiUpdateAuditConstraintName);

        (await ReadPoiRowAsync(database, poiId)).Should().BeEquivalentTo(poiBefore);
        (await ReadOpeningHourRowsAsync(database, poiId)).Should().Equal(hoursBefore);
        (await ReadTagIdsAsync(database, poiId)).Should().Equal(tagsBefore);
        (await CountAuditRowsAsync(database, poiId, AuditActionTypes.PoiUpdate)).Should().Be(0);
        (await CountAsync(database, "dbo.AuditLogs", poiId: null, $"action_type = '{AuditActionTypes.PoiUpdate}'"))
            .Should().Be(0);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TwoConcurrentUpdates_OnlyOneWins()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedReferencesAsync(database);
        var contendedRaces = 0;

        for (var iteration = 0; iteration < 3; iteration++)
        {
            var name = $"UC-52 Concurrent POI {iteration}";
            var poiId = await SeedPoiAsync(database, seed, name, SeedDays, [seed.TagIds[0]]);
            var baseCommand = BaseCommand(poiId, seed, name, [seed.TagIds[0]]);
            var commandA = baseCommand with
            {
                Name = $"{name} Winner A",
                OpeningHours = [new CreatePoiOpeningHourInput(5, SeedOpen, SeedClose, false)],
                TagIds = [seed.TagIds[1]],
            };
            var commandB = baseCommand with
            {
                Name = $"{name} Winner B",
                OpeningHours = [new CreatePoiOpeningHourInput(6, null, null, true)],
                TagIds = [seed.TagIds[2]],
            };
            var (gateA, gateB) = LockContentionGate.CreatePair(database.ConnectionString);

            var results = await Task.WhenAll(
                Task.Run(() => UpdateAsync(database, seed.StaffId, FirstUpdateTime, commandA, gateA)),
                Task.Run(() => UpdateAsync(database, seed.AdminId, FirstUpdateTime, commandB, gateB)));

            contendedRaces += gateA.ObservedWaiters + gateB.ObservedWaiters > 0 ? 1 : 0;
            results.Count(result => result.IsSuccess).Should().Be(1);
            var loser = results.Single(result => result.IsFailure);
            loser.ErrorCode.Should().Be(PoiErrorCodes.StaleVersion);

            var winnerIsA = results[0].IsSuccess;
            output.WriteLine($"Iteration {iteration}: winner {(winnerIsA ? "A" : "B")}, "
                + $"blocked lock requests seen A={gateA.ObservedWaiters} B={gateB.ObservedWaiters}");
            var poi = await ReadPoiRowAsync(database, poiId);
            poi["name"].Should().Be(winnerIsA ? commandA.Name : commandB.Name);
            poi["updated_at"].Should().Be(FirstUpdateTime.UtcDateTime);
            (await ReadOpeningHourRowsAsync(database, poiId)).Should().Equal(
                winnerIsA ? "5|08:00|17:00|open" : "6|null|null|closed");
            (await ReadTagIdsAsync(database, poiId)).Should().Equal(
                winnerIsA ? seed.TagIds[1] : seed.TagIds[2]);
            (await CountAuditRowsAsync(database, poiId, AuditActionTypes.PoiUpdate)).Should().Be(1);
        }

        contendedRaces.Should().Be(3, "each race must really block one request on the POI lock");
    }

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateRacingDeactivate_SerializesWithoutInterleaving(bool deactivateFirst)
    {
        const int iterations = 3;
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedReferencesAsync(database);
        var outcomes = new List<string>();

        for (var iteration = 0; iteration < iterations; iteration++)
        {
            var name = $"UC-52 Race POI {iteration}";
            var poiId = await SeedPoiAsync(database, seed, name, SeedDays, [seed.TagIds[0]]);
            var originalHours = await ReadOpeningHourRowsAsync(database, poiId);
            var token = await ReadReferenceTokenAsync(database, seed.AdminId, poiId);
            var update = BaseCommand(poiId, seed, name, [seed.TagIds[0]]) with
            {
                Name = $"{name} Updated",
                OpeningHours = [new CreatePoiOpeningHourInput(4, new TimeOnly(7, 0), new TimeOnly(11, 0), false)],
                TagIds = [seed.TagIds[1]],
            };
            var deactivate = new DeactivatePoiCommand
            {
                PoiId = poiId,
                Reason = "UC-52 race: site closed.",
                ReferenceSnapshotToken = token,
                IdempotencyKey = Guid.NewGuid(),
            };
            // The gate forces the order: the designated second request sends its lock call only after
            // the first holds the lock, and the first keeps it until SQL Server shows that call waiting.
            var (firstGate, secondGate) = LockContentionGate.CreateOrderedPair(database.ConnectionString);
            var (deactivateGate, updateGate) = deactivateFirst ? (firstGate, secondGate) : (secondGate, firstGate);

            // The gate, not task scheduling, decides which request takes the POI lock first.
            var updateTask = Task.Run(() => UpdateAsync(database, seed.AdminId, FirstUpdateTime, update, updateGate));
            var deactivateTask = Task.Run(() => DeactivateAsync(
                database, seed.AdminId, SecondUpdateTime, deactivate, deactivateGate));

            await Task.WhenAll(updateTask, deactivateTask);
            var updateResult = await updateTask;
            var deactivateResult = await deactivateTask;

            firstGate.AcquiredOrder.Should().Be(1, "the designated first request must take the POI lock first");
            secondGate.AcquiredOrder.Should().Be(2, "the designated second request must take the POI lock second");
            firstGate.ObservedWaiters.Should().BeGreaterThan(
                0, "the second request must really wait on the POI lock while the first holds it");
            var poi = await ReadPoiRowAsync(database, poiId);
            var hours = await ReadOpeningHourRowsAsync(database, poiId);
            var tags = await ReadTagIdsAsync(database, poiId);
            var updateAuditIds = await ReadAuditIdsAsync(database, poiId, AuditActionTypes.PoiUpdate);
            var deactivateAuditIds = await ReadAuditIdsAsync(database, poiId, AuditActionTypes.PoiDeactivated);

            if (deactivateFirst)
            {
                // AC8 / D3: the update sees the Inactive POI after taking the lock (Inactive is checked
                // before the version, so not Poi.StaleVersion) and stores nothing.
                outcomes.Add("deactivate-first: update rejected with Poi.Inactive");
                deactivateResult.IsSuccess.Should().BeTrue(Describe(deactivateResult));
                updateResult.IsFailure.Should().BeTrue("the POI was already Inactive when the update took the lock");
                updateResult.ErrorCode.Should().Be(PoiErrorCodes.Inactive);
                poi["status"].Should().Be(nameof(PointOfInterestStatus.Inactive));
                poi["name"].Should().Be(name);
                poi["updated_at"].Should().Be(SecondUpdateTime.UtcDateTime);
                hours.Should().Equal(originalHours);
                tags.Should().Equal(seed.TagIds[0]);
                updateAuditIds.Should().BeEmpty();
                deactivateAuditIds.Should().ContainSingle();
            }
            else
            {
                // The update commits first; the deactivation then sees the UPDATED row. Deactivate cannot
                // fail with POI.ReferenceMismatch here: the POI has no itinerary, route or booking
                // references and an update never changes them, so the reference token stays valid.
                outcomes.Add("update-first: deactivate succeeded on the updated data");
                updateResult.IsSuccess.Should().BeTrue(Describe(updateResult));
                deactivateResult.IsSuccess.Should().BeTrue(Describe(deactivateResult));
                poi["name"].Should().Be(update.Name);
                poi["status"].Should().Be(nameof(PointOfInterestStatus.Inactive));
                poi["updated_at"].Should().Be(SecondUpdateTime.UtcDateTime);
                hours.Should().Equal("4|07:00|11:00|open");
                tags.Should().Equal(seed.TagIds[1]);
                updateAuditIds.Should().ContainSingle();
                deactivateAuditIds.Should().ContainSingle()
                    .Which.Should().BeGreaterThan(updateAuditIds[0]);
            }

            output.WriteLine($"Iteration {iteration}: {outcomes[^1]}; lock order first={firstGate.AcquiredOrder} "
                + $"second={secondGate.AcquiredOrder}; blocked lock requests seen by first={firstGate.ObservedWaiters}");
        }

        // Branch coverage: every race ran in the forced order and produced that order's outcome.
        outcomes.Should().HaveCount(iterations).And.OnlyContain(outcome =>
            outcome.StartsWith(deactivateFirst ? "deactivate-first:" : "update-first:", StringComparison.Ordinal));
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Handle_PreservesNonEditableColumns()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedReferencesAsync(database);
        var poiId = await SeedPoiAsync(database, seed, "UC-52 Preserve POI", SeedDays, [seed.TagIds[0]]);
        await database.ExecuteNonQueryAsync($"""
            UPDATE catalog.POIs
            SET scenic_score = 7.5,
                photo_rating = 8.5,
                estimated_visit_cost = 125000.00,
                source_url = N'https://example.org/uc52-preserve',
                verified_at = '2026-10-01T03:04:05',
                tripadvisor_location_id = 987654
            WHERE poi_id = {poiId};
            """);
        string[] preserved =
        [
            "scenic_score", "photo_rating", "estimated_visit_cost", "source_url", "verified_at",
            "tripadvisor_location_id", "created_by", "created_at",
        ];
        var before = await ReadPoiRowAsync(database, poiId);
        before["scenic_score"].Should().Be(7.5m, "the seed must give the preserved columns real values");

        var command = BaseCommand(poiId, seed, "UC-52 Preserve POI", [seed.TagIds[0]]) with
        {
            Name = "UC-52 Preserve POI Edited",
            CategoryId = seed.OtherCategoryId,
            Latitude = 10.762622m,
            Longitude = 106.660172m,
            Address = "Ho Chi Minh City",
            Description = null,
            IndoorOutdoor = IndoorOutdoorType.Indoor,
            AverageVisitDurationMinutes = 45,
            HasShelter = true,
            OpeningHours = [new CreatePoiOpeningHourInput(6, null, null, true)],
            TagIds = [seed.TagIds[1], seed.TagIds[2]],
        };
        var result = await UpdateAsync(database, seed.StaffId, FirstUpdateTime, command);

        result.IsSuccess.Should().BeTrue(Describe(result));
        result.Value.ChangedFields.Should().HaveCount(11, "every editable field changed");
        var after = await ReadPoiRowAsync(database, poiId);
        foreach (var column in preserved)
        {
            after[column].Should().Be(before[column], $"{column} is not editable by UC-52");
        }

        after["status"].Should().Be(nameof(PointOfInterestStatus.Active));
        after["name"].Should().Be("UC-52 Preserve POI Edited");
        after["category_id"].Should().Be(seed.OtherCategoryId);
        after["latitude"].Should().Be(10.762622m);
        after["longitude"].Should().Be(106.660172m);
        after["address"].Should().Be("Ho Chi Minh City");
        after["description"].Should().BeNull();
        after["indoor_outdoor"].Should().Be(nameof(IndoorOutdoorType.Indoor));
        after["indoor_outdoor_reviewed_at_utc"].Should().Be(FirstUpdateTime.UtcDateTime);
        after["avg_visit_duration_minutes"].Should().Be(45);
        after["has_shelter"].Should().Be(true);
        after["updated_at"].Should().Be(FirstUpdateTime.UtcDateTime);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Handle_EfLoadedTagMappingsWithoutTagNavigation_AreReconciledByTagId()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedReferencesAsync(database);
        var (tagA, tagB, tagC, tagD) = (seed.TagIds[0], seed.TagIds[1], seed.TagIds[2], seed.TagIds[3]);
        var poiId = await SeedPoiAsync(database, seed, "UC-52 Tag Reconcile POI", SeedDays, [tagA, tagB]);

        // Premise: a fresh context loads the mappings with TagId only; the Tag navigation is not set.
        await using (var freshContext = database.CreateDbContext())
        {
            var loaded = await freshContext.PointsOfInterest
                .Include(poi => poi.PoiTags)
                .SingleAsync(poi => poi.Id == poiId);
            loaded.PoiTags.Select(mapping => mapping.TagId).Should().BeEquivalentTo([tagA, tagB]);
            loaded.PoiTags.Should().OnlyContain(mapping => mapping.Tag == null);
        }

        var baseCommand = BaseCommand(poiId, seed, "UC-52 Tag Reconcile POI", [tagA, tagB]);

        // Tag A is removed while its Tag navigation is not loaded (only B and C are queried).
        var first = await UpdateAsync(
            database, seed.StaffId, FirstUpdateTime, baseCommand with { TagIds = [tagB, tagC] });

        first.IsSuccess.Should().BeTrue(Describe(first));
        first.Value.ChangedFields.Should().Equal(PoiMasterDataFields.TagIds);
        first.Value.Poi.TagIds.Should().BeEquivalentTo([tagB, tagC]);
        (await ReadTagIdsAsync(database, poiId)).Should().Equal(tagB, tagC);

        // Every mapping removed without navigation, one tag added.
        var second = await UpdateAsync(
            database,
            seed.StaffId,
            SecondUpdateTime,
            baseCommand with { TagIds = [tagD], ExpectedUpdatedAtUtc = FirstUpdateTime });

        second.IsSuccess.Should().BeTrue(Describe(second));
        (await ReadTagIdsAsync(database, poiId)).Should().Equal(tagD);
        (await CountAsync(database, "catalog.POITagMap", poiId, $"tag_id IN ({tagA}, {tagB}, {tagC})"))
            .Should().Be(0);
        (await ReadOpeningHourRowsAsync(database, poiId)).Should().HaveCount(SeedDays.Length);
    }

    private static async Task<Result<UpdatePoiResultDto>> UpdateAsync(
        SqlServerTestDatabase database,
        long actorId,
        DateTimeOffset now,
        UpdatePoiCommand command,
        params IInterceptor[] interceptors)
    {
        // A fresh context per call, as each HTTP request gets its own scope in production.
        await using var context = database.CreateDbContext(interceptors);
        var handler = new UpdatePoiCommandHandler(
            context,
            new TestCurrentUserService(actorId),
            new TestDateTimeProvider(now),
            new SqlServerPoiDeactivationLock(context));
        return await handler.Handle(command, CancellationToken.None);
    }

    private static async Task<Result<DeactivatePoiResultDto>> DeactivateAsync(
        SqlServerTestDatabase database,
        long actorId,
        DateTimeOffset now,
        DeactivatePoiCommand command,
        params IInterceptor[] interceptors)
    {
        await using var context = database.CreateDbContext(interceptors);
        var handler = new DeactivatePoiCommandHandler(
            context,
            new TestCurrentUserService(actorId),
            new TestDateTimeProvider(now),
            new SqlServerPoiDeactivationLock(context));
        return await handler.Handle(command, CancellationToken.None);
    }

    private static async Task<string> ReadReferenceTokenAsync(
        SqlServerTestDatabase database,
        long adminId,
        long poiId)
    {
        await using var context = database.CreateDbContext();
        var handler = new GetPoiDeactivationReferencesQueryHandler(context, new TestCurrentUserService(adminId));
        var result = await handler.Handle(new GetPoiDeactivationReferencesQuery(poiId), CancellationToken.None);
        result.IsSuccess.Should().BeTrue(Describe(result));
        return result.Value.ReferenceSnapshotToken;
    }

    private static UpdatePoiCommand BaseCommand(
        long poiId,
        SeedResult seed,
        string name,
        IReadOnlyCollection<int> tagIds) =>
        new(
            name,
            seed.CategoryId,
            SeedLatitude,
            SeedLongitude,
            SeedAddress,
            SeedDescription,
            IndoorOutdoorType.Outdoor,
            PointOfInterest.DefaultAverageVisitDurationMinutes,
            false,
            SeedDays.Select(day => new CreatePoiOpeningHourInput(day, SeedOpen, SeedClose, false)).ToArray(),
            tagIds,
            SeedTime)
        {
            PoiId = poiId,
        };

    private static async Task<SeedResult> SeedReferencesAsync(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var staff = NewUser(UserRole.Staff, suffix);
        var admin = NewUser(UserRole.Administrator, suffix);
        var category = PoiCategory.Create($"UC-52 Category {suffix}", null);
        var otherCategory = PoiCategory.Create($"UC-52 Other Category {suffix}", null);
        var tags = new[] { "A", "B", "C", "D" }.Select(label => Tag.Create($"UC-52 Tag {label} {suffix}")).ToArray();

        context.Users.AddRange(staff, admin);
        context.PoiCategories.AddRange(category, otherCategory);
        context.Tags.AddRange(tags);
        await context.SaveChangesAsync();

        // Tag ids ascending, so TagIds[0] < TagIds[1] < ... matches the ORDER BY tag_id of the raw reads.
        return new SeedResult(
            staff.Id,
            admin.Id,
            category.Id,
            otherCategory.Id,
            tags.Select(tag => tag.Id).Order().ToArray());
    }

    private static string Describe(Result result) =>
        $"the handler returned {result.ErrorCode}: {result.ErrorMessage}";

    private static User NewUser(UserRole role, string suffix) =>
        new()
        {
            Email = $"uc52-{role}-{suffix}@test.local".ToLowerInvariant(),
            FullName = $"UC-52 {role}",
            Role = role,
            Status = AccountStatus.Active,
            CreatedAtUtc = SeedTime,
            UpdatedAtUtc = SeedTime,
            EmailVerifiedAtUtc = SeedTime,
        };

    private static async Task<long> SeedPoiAsync(
        SqlServerTestDatabase database,
        SeedResult seed,
        string name,
        IEnumerable<byte> days,
        IReadOnlyCollection<int> tagIds)
    {
        await using var context = database.CreateDbContext();
        var category = await context.PoiCategories.SingleAsync(item => item.Id == seed.CategoryId);
        var tags = await context.Tags.Where(tag => tagIds.Contains(tag.Id)).ToListAsync();
        var poi = PointOfInterest.Create(
            category,
            name,
            SeedLatitude,
            SeedLongitude,
            seed.AdminId,
            SeedTime,
            SeedAddress,
            SeedDescription);
        foreach (var day in days)
        {
            poi.AddOpeningHour(PoiOpeningHour.Create(day, SeedOpen, SeedClose, false));
        }

        foreach (var tag in tags)
        {
            poi.AddTag(tag);
        }

        context.PointsOfInterest.Add(poi);
        await context.SaveChangesAsync();
        return poi.Id;
    }

    private static async Task<IReadOnlyList<string>> ReadOpeningHourRowsAsync(
        SqlServerTestDatabase database,
        long poiId) =>
        await QueryAsync(
            database,
            """
            SELECT day_of_week, open_time, close_time, is_closed
            FROM catalog.POIOpeningHours
            WHERE poi_id = @poiId
            ORDER BY day_of_week;
            """,
            reader => string.Join(
                '|',
                reader.GetByte(0),
                FormatTime(reader, 1),
                FormatTime(reader, 2),
                reader.GetBoolean(3) ? "closed" : "open"),
            ("@poiId", poiId));

    private static string FormatTime(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? "null" : reader.GetTimeSpan(ordinal).ToString(@"hh\:mm");

    private static async Task<IReadOnlyList<int>> ReadTagIdsAsync(SqlServerTestDatabase database, long poiId) =>
        await QueryAsync(
            database,
            "SELECT tag_id FROM catalog.POITagMap WHERE poi_id = @poiId ORDER BY tag_id;",
            reader => reader.GetInt32(0),
            ("@poiId", poiId));

    private static async Task<IReadOnlyDictionary<string, object?>> ReadPoiRowAsync(
        SqlServerTestDatabase database,
        long poiId)
    {
        var rows = await QueryAsync(
            database,
            """
            SELECT name, category_id, description, latitude, longitude, address, indoor_outdoor,
                   indoor_outdoor_reviewed_at_utc, scenic_score, photo_rating,
                   avg_visit_duration_minutes, has_shelter, estimated_visit_cost, source_url,
                   tripadvisor_location_id, verified_at, status, created_by, created_at, updated_at
            FROM catalog.POIs
            WHERE poi_id = @poiId;
            """,
            ReadRow,
            ("@poiId", poiId));
        return rows.Should().ContainSingle().Subject;
    }

    private static async Task<IReadOnlyList<long>> ReadAuditIdsAsync(
        SqlServerTestDatabase database,
        long poiId,
        string actionType) =>
        await QueryAsync(
            database,
            """
            SELECT audit_log_id
            FROM dbo.AuditLogs
            WHERE affected_entity = @entity AND affected_entity_id = @poiId AND action_type = @actionType
            ORDER BY audit_log_id;
            """,
            reader => reader.GetInt64(0),
            ("@entity", AuditEntityTypes.PointOfInterest),
            ("@poiId", poiId),
            ("@actionType", actionType));

    private static async Task<int> CountAuditRowsAsync(
        SqlServerTestDatabase database,
        long poiId,
        string actionType) =>
        (await ReadAuditIdsAsync(database, poiId, actionType)).Count;

    private static async Task<int> CountAsync(
        SqlServerTestDatabase database,
        string table,
        long? poiId,
        string? extraFilter = null)
    {
        var filters = new List<string>();
        if (poiId.HasValue)
        {
            filters.Add(table == "dbo.AuditLogs" ? "affected_entity_id = @poiId" : "poi_id = @poiId");
        }

        if (extraFilter is not null)
        {
            filters.Add(extraFilter);
        }

        var where = filters.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", filters);
        var counts = await QueryAsync(
            database,
            $"SELECT COUNT(*) FROM {table}{where};",
            reader => reader.GetInt32(0),
            ("@poiId", poiId ?? 0));
        return counts.Single();
    }

    private static Dictionary<string, object?> ReadRow(SqlDataReader reader)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var ordinal = 0; ordinal < reader.FieldCount; ordinal++)
        {
            row[reader.GetName(ordinal)] = reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal);
        }

        return row;
    }

    // Raw ADO.NET on a new connection, so the evidence never comes from an EF context or cache.
    private static async Task<IReadOnlyList<T>> QueryAsync<T>(
        SqlServerTestDatabase database,
        string sql,
        Func<SqlDataReader, T> map,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (parameterName, value) in parameters)
        {
            command.Parameters.AddWithValue(parameterName, value);
        }

        var rows = new List<T>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    private static int CountOccurrences(string text, string value) =>
        Regex.Matches(text, Regex.Escape(value)).Count;

    private sealed record SeedResult(
        long StaffId,
        long AdminId,
        int CategoryId,
        int OtherCategoryId,
        int[] TagIds);

    /// <summary>
    /// Makes a race real and its order deterministic. Whichever request acquires the POI application lock
    /// first holds it until the other request has sent its own lock call and SQL Server shows that call
    /// waiting. In an ordered pair the second request does not even send its lock call until the first
    /// one holds the lock, so the order never depends on task scheduling.
    /// </summary>
    private sealed class LockContentionGate(string connectionString) : DbCommandInterceptor
    {
        private static readonly TimeSpan WaitBudget = TimeSpan.FromSeconds(10);

        private readonly TaskCompletionSource _lockRequested =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _lockAcquired =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _held;
        private LockContentionGate? _mustAcquireFirst;

        /// <summary>Gets the blocked lock requests SQL Server showed while this gate held the lock.</summary>
        public int ObservedWaiters { get; private set; }

        /// <summary>Gets 1 or 2: the position in which this gate's request took the lock (0 = never).</summary>
        public int AcquiredOrder { get; private set; }

        private LockContentionGate Other { get; set; } = null!;

        public static (LockContentionGate First, LockContentionGate Second) CreatePair(string connectionString)
        {
            var first = new LockContentionGate(connectionString);
            var second = new LockContentionGate(connectionString);
            first.Other = second;
            second.Other = first;
            return (first, second);
        }

        /// <summary>Creates a pair where the second request waits for the first to hold the lock.</summary>
        public static (LockContentionGate First, LockContentionGate Second) CreateOrderedPair(string connectionString)
        {
            var (first, second) = CreatePair(connectionString);
            second._mustAcquireFirst = first;
            return (first, second);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (IsLockRequest(command))
            {
                if (_mustAcquireFirst is not null)
                {
                    await _mustAcquireFirst._lockAcquired.Task.WaitAsync(WaitBudget, cancellationToken);
                }

                _lockRequested.TrySetResult();
            }

            return await base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (IsLockRequest(command) && Interlocked.Exchange(ref _held, 1) == 0)
            {
                // The other request can only hold the lock already if it took it first and released it,
                // so it is the loser when the other gate is marked held. The loser has nothing left to
                // wait for; the winner keeps the lock until the other request is really blocked on it.
                var isWinner = Volatile.Read(ref Other._held) == 0;
                AcquiredOrder = isWinner ? 1 : 2;
                _lockAcquired.TrySetResult();
                if (isWinner)
                {
                    await Other._lockRequested.Task.WaitAsync(WaitBudget, cancellationToken);
                    ObservedWaiters = await WaitForBlockedLockRequestAsync(cancellationToken);
                }
            }

            return await base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }

        private static bool IsLockRequest(DbCommand command) =>
            command.CommandText.Contains("sp_getapplock", StringComparison.Ordinal);

        private async Task<int> WaitForBlockedLockRequestAsync(CancellationToken cancellationToken)
        {
            var deadline = DateTime.UtcNow + WaitBudget;
            while (true)
            {
                await using var connection = new SqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var probe = connection.CreateCommand();
                probe.CommandText = """
                    SELECT COUNT(*)
                    FROM sys.dm_tran_locks
                    WHERE resource_type = 'APPLICATION'
                      AND request_status = 'WAIT'
                      AND resource_database_id = DB_ID();
                    """;
                var waiters = (int)(await probe.ExecuteScalarAsync(cancellationToken))!;
                if (waiters > 0)
                {
                    return waiters;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    return 0;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            }
        }
    }

    private sealed class TestCurrentUserService(long userId) : ICurrentUserService
    {
        public long? UserId { get; } = userId;

        public string? Role => null;
    }

    private sealed class TestDateTimeProvider(DateTimeOffset utcNow) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }
}