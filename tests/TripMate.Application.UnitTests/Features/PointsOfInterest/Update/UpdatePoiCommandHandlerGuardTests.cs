using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Update;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.Features.PointsOfInterest.PoiUpdateTestSeeds;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Update;

/// <summary>Duplicate check (D8) and MSG194 reference confirmation (D5) of the Update POI handler.</summary>
public class UpdatePoiCommandHandlerGuardTests
{
    private const string OtherPoiName = "Cham Museum";
    private const string DuplicateMessage = "An active POI with the same name and location already exists.";
    private const decimal SeedLatitude = 16.061234m;
    private const decimal SeedLongitude = 108.247654m;
    private const decimal ElsewhereLatitude = 16.5m;
    private const decimal ElsewhereLongitude = 108.5m;

    private static readonly DateTimeOffset UpdateNow = Now.AddHours(2);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_NameOrCoordinateChangeMatchingOtherActivePoi_ReturnsPossibleDuplicateWithExistingId(
        bool coordinateChange)
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");
        var other = await SeedPoi(db, OtherPoiName, category.Id);
        var poi = await SeedPoi(db, coordinateChange ? OtherPoiName : "My Khe Beach", category.Id);
        if (coordinateChange)
        {
            await MovePoiAsync(db, poi, category, ElsewhereLatitude, ElsewhereLongitude);
        }

        var otherId = other.Id;
        var before = await SnapshotAsync(dbName, poi.Id);
        var command = coordinateChange
            ? CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
            {
                Latitude = SeedLatitude,
                Longitude = SeedLongitude,
            }
            : CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with { Name = "  cham MUSEUM " };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiErrorCodes.PossibleDuplicate);
        result.ErrorMessage.Should().Be(DuplicateMessage);
        result.ErrorMetadata.Should().ContainKey("existingPoiId").WhoseValue.Should().Be(otherId);
        result.ErrorMetadata.Should().HaveCount(1);
        await AssertNothingWrittenAsync(dbName, poi.Id, before);
    }

    [Fact]
    public async Task Handle_NameOrCoordinateChangeMatchingOtherActivePoiWithConfirmDuplicate_Succeeds()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Administrator);
        var category = await SeedCategory(db, "Museum");
        await SeedPoi(db, OtherPoiName, category.Id);
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            Name = OtherPoiName,
            ConfirmDuplicate = true,
        };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal("name");
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PointsOfInterest.SingleAsync(p => p.Id == poi.Id)).Name.Should().Be(OtherPoiName);
        (await verify.AuditLogs.SingleAsync()).AffectedEntityId.Should().Be(poi.Id);
    }

    [Fact]
    public async Task Handle_MatchIgnoresThisPoiAndInactivePois()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");
        await SeedPoi(db, "Old Pagoda", category.Id, status: PointOfInterestStatus.Inactive);
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var poiId = poi.Id;

        // Changes only the letter case: the POI itself would match (same coordinates, same name
        // ignoring case) if it were not excluded.
        var recase = CommandFrom(poi.ToMasterData(), poiId, poi.UpdatedAtUtc) with { Name = "MY KHE BEACH" };
        db.ChangeTracker.Clear();
        var first = await CreateHandler(db, actor.Id).Handle(recase, CancellationToken.None);
        first.IsSuccess.Should().BeTrue();

        // Takes the name of an Inactive POI that has the same coordinates.
        db.ChangeTracker.Clear();
        var current = await LoadAsync(db, poiId);
        var rename = CommandFrom(current.ToMasterData(), poiId, current.UpdatedAtUtc) with { Name = "Old Pagoda" };
        db.ChangeTracker.Clear();
        var second = await CreateHandler(db, actor.Id).Handle(rename, CancellationToken.None);

        second.IsSuccess.Should().BeTrue();
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PointsOfInterest.SingleAsync(p => p.Id == poiId)).Name.Should().Be("Old Pagoda");
        (await verify.AuditLogs.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Handle_NeitherNameNorCoordinatesChanged_SkipsDuplicateCheck()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Museum");

        // A legacy duplicate: both POIs share name and coordinates already.
        await SeedPoi(db, OtherPoiName, category.Id);
        var poi = await SeedPoi(db, OtherPoiName, category.Id);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            Description = "Cham relics",
        };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal("description");
    }

    [Theory]
    [InlineData("latitude", 2)]
    [InlineData("longitude", 2)]
    [InlineData("openingHours", 2)]
    [InlineData("categoryId", 0)]
    public async Task Handle_PlanningAffectingChangeOnReferencedPoiWithoutToken_ReturnsReferenceMismatchWithMsg194Metadata(
        string changedField,
        int openBookings)
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var beach = await SeedCategory(db, "Beach");
        var museum = await SeedCategory(db, "Museum");
        var poi = await SeedPoi(db, "My Khe Beach", beach.Id);
        await SeedReferences(db, poi.Id, itineraries: 2, routes: 1, pendingBookings: openBookings);
        var before = await SnapshotAsync(dbName, poi.Id);
        var command = PlanningChange(poi, changedField, museum.Id);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiDeactivationErrors.ReferenceMismatch);
        result.ErrorMessage.Should().Be(PoiDeactivationErrors.ReferenceMismatchMessage);
        result.ErrorMetadata.Should().HaveCount(5);
        result.ErrorMetadata["messageCode"].Should().Be(PoiDeactivationErrors.Msg194);
        result.ErrorMetadata["activeItinerariesCount"].Should().Be(2);
        result.ErrorMetadata["activeRoutesCount"].Should().Be(1);
        result.ErrorMetadata["openCommercialBookingsCount"].Should().Be(openBookings);
        result.ErrorMetadata["referenceSnapshotToken"].Should().BeOfType<string>()
            .Which.Should().NotBeNullOrWhiteSpace();
        await AssertNothingWrittenAsync(dbName, poi.Id, before);
    }

    [Fact]
    public async Task Handle_PlanningAffectingChangeOnReferencedPoiWithStaleToken_ReturnsReferenceMismatch()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        await SeedReferences(db, poi.Id, itineraries: 1, routes: 1, pendingBookings: 1);
        var before = await SnapshotAsync(dbName, poi.Id);
        var command = PlanningChange(poi, "latitude", category.Id) with { ReferenceSnapshotToken = "STALE-TOKEN" };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PoiDeactivationErrors.ReferenceMismatch);
        result.ErrorMetadata["messageCode"].Should().Be(PoiDeactivationErrors.Msg194);
        result.ErrorMetadata["referenceSnapshotToken"].Should().NotBe("STALE-TOKEN");
        await AssertNothingWrittenAsync(dbName, poi.Id, before);
    }

    [Fact]
    public async Task Handle_PlanningAffectingChangeOnReferencedPoiWithCurrentToken_SucceedsAndAuditAfterDataHasAcknowledgedReferences()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        await SeedReferences(db, poi.Id, itineraries: 2, routes: 1, pendingBookings: 3);
        var command = PlanningChange(poi, "latitude", category.Id);
        db.ChangeTracker.Clear();

        // The client first receives the MSG194 token, then resubmits with it.
        var rejected = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);
        rejected.ErrorCode.Should().Be(PoiDeactivationErrors.ReferenceMismatch);
        var token = (string)rejected.ErrorMetadata["referenceSnapshotToken"]!;
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id)
            .Handle(command with { ReferenceSnapshotToken = token.ToLowerInvariant() }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal("latitude");
        await using var verify = TestDbContext.Create(dbName);
        (await verify.PointsOfInterest.SingleAsync(p => p.Id == poi.Id)).Latitude.Should().Be(ElsewhereLatitude);
        var audit = await verify.AuditLogs.SingleAsync();
        using var afterJson = JsonDocument.Parse(audit.AfterData!);
        var acknowledged = afterJson.RootElement.GetProperty("acknowledgedReferences");
        acknowledged.GetProperty("activeItinerariesCount").GetInt32().Should().Be(2);
        acknowledged.GetProperty("activeRoutesCount").GetInt32().Should().Be(1);
        acknowledged.GetProperty("openCommercialBookingsCount").GetInt32().Should().Be(3);
        acknowledged.GetProperty("referenceSnapshotToken").GetString().Should().Be(token);
    }

    [Fact]
    public async Task Handle_NonPlanningChangeOnReferencedPoi_NeedsNoToken()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var tag = await SeedTag(db, "family");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        await SeedReferences(db, poi.Id, itineraries: 2, routes: 1, pendingBookings: 1);
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc) with
        {
            Name = "My Khe Beach Resort",
            Description = "Sandy beach",
            TagIds = [tag.Id],
            HasShelter = true,
            ReferenceSnapshotToken = "IGNORED-TOKEN",
        };
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal("description", "hasShelter", "name", "tagIds");
        await using var verify = TestDbContext.Create(dbName);
        var audit = await verify.AuditLogs.SingleAsync();
        using var afterJson = JsonDocument.Parse(audit.AfterData!);
        afterJson.RootElement.GetProperty("acknowledgedReferences").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Handle_PlanningChangeOnUnreferencedPoi_NeedsNoToken()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var db = TestDbContext.Create(dbName);
        var actor = await SeedUser(db, UserRole.Staff);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var command = PlanningChange(poi, "latitude", category.Id);
        db.ChangeTracker.Clear();

        var result = await CreateHandler(db, actor.Id).Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal("latitude");
        await using var verify = TestDbContext.Create(dbName);
        var audit = await verify.AuditLogs.SingleAsync();
        using var afterJson = JsonDocument.Parse(audit.AfterData!);
        afterJson.RootElement.GetProperty("acknowledgedReferences").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static UpdatePoiCommand PlanningChange(PointOfInterest poi, string field, int otherCategoryId)
    {
        var command = CommandFrom(poi.ToMasterData(), poi.Id, poi.UpdatedAtUtc);
        return field switch
        {
            "latitude" => command with { Latitude = ElsewhereLatitude },
            "longitude" => command with { Longitude = ElsewhereLongitude },
            "openingHours" => command with
            {
                OpeningHours = [new CreatePoiOpeningHourInput(1, new TimeOnly(9, 0), new TimeOnly(17, 0), false)],
            },
            "categoryId" => command with { CategoryId = otherCategoryId },
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unknown planning field."),
        };
    }

    private static async Task MovePoiAsync(
        TestDbContext db,
        PointOfInterest poi,
        PoiCategory category,
        decimal latitude,
        decimal longitude)
    {
        poi.ApplyMasterData(
            poi.ToMasterData() with { Latitude = latitude, Longitude = longitude },
            category,
            [],
            Now);
        await db.SaveChangesAsync();
    }

    private static Task<PointOfInterest> LoadAsync(TestDbContext db, long poiId) =>
        db.PointsOfInterest
            .Include(p => p.OpeningHours)
            .Include(p => p.PoiTags)
            .SingleAsync(p => p.Id == poiId);

    private static async Task<PoiSnapshot> SnapshotAsync(string dbName, long poiId)
    {
        await using var verify = TestDbContext.Create(dbName);
        var stored = await LoadAsync(verify, poiId);
        return new PoiSnapshot(stored.ToMasterData(), stored.UpdatedAtUtc);
    }

    private static async Task AssertNothingWrittenAsync(string dbName, long poiId, PoiSnapshot expected)
    {
        await using var verify = TestDbContext.Create(dbName);
        (await verify.AuditLogs.CountAsync()).Should().Be(0);
        var stored = await LoadAsync(verify, poiId);
        stored.UpdatedAtUtc.Should().Be(expected.UpdatedAtUtc);
        stored.ToMasterData().Should().BeEquivalentTo(expected.Data);
    }

    private static UpdatePoiCommandHandler CreateHandler(TestDbContext db, long? actorId) =>
        new(
            db,
            new FakeCurrentUserService { UserId = actorId },
            new FakeDateTimeProvider { UtcNow = UpdateNow },
            new StubPoiDeactivationLock());

    private static UpdatePoiCommand CommandFrom(
        PoiMasterData data,
        long poiId,
        DateTimeOffset expectedUpdatedAtUtc) =>
        new(
            data.Name,
            data.CategoryId,
            data.Latitude,
            data.Longitude,
            data.Address,
            data.Description,
            data.IndoorOutdoor,
            data.AverageVisitDurationMinutes,
            data.HasShelter,
            data.OpeningHours
                .Select(hour => new CreatePoiOpeningHourInput(
                    hour.DayOfWeek,
                    hour.OpenTime,
                    hour.CloseTime,
                    hour.IsClosed))
                .ToArray(),
            data.TagIds.ToArray(),
            expectedUpdatedAtUtc)
        {
            PoiId = poiId,
        };

    private sealed record PoiSnapshot(PoiMasterData Data, DateTimeOffset UpdatedAtUtc);

    private sealed class StubPoiDeactivationLock : IPoiDeactivationLock
    {
        public Task AcquireAsync(long poiId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}