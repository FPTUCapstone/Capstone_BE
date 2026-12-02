using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Routes;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Routes;

public class UpdateRouteTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T10:00:00Z");

    private sealed record Seeded(User Staff, PointOfInterest A, PointOfInterest B, PointOfInterest C,
        RouteSegment Route, RouteSegment Other);

    [Fact]
    public async Task ValidUpdate_PersistsChangesAndWritesAuditWithChangedFields()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        var command = Command(seed.Route) with { DistanceKm = 4.25m, RouteNote = "  Via the bridge  " };

        var result = await Handler(db, seed.Staff.Id).Handle(command, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.MessageCode.Should().Be(RouteErrors.Msg140);
        result.Value.Message.Should().Be(RouteErrors.Updated);
        result.Value.ChangedFields.Should().Equal("distanceKm", "routeNote");
        result.Value.ConcurrencyToken.Should().NotBe(command.ConcurrencyToken);
        var stored = await db.RouteSegments.SingleAsync(route => route.Id == seed.Route.Id);
        stored.DistanceKm.Should().Be(4.25m);
        stored.RouteNote.Should().Be("Via the bridge");
        var audit = await db.AuditLogs.SingleAsync();
        audit.ActionType.Should().Be(AuditActionTypes.RouteUpdate);
        audit.AffectedEntity.Should().Be(AuditEntityTypes.RouteSegment);
        audit.AffectedEntityId.Should().Be(seed.Route.Id);
        using var before = JsonDocument.Parse(audit.BeforeData!);
        using var after = JsonDocument.Parse(audit.AfterData!);
        before.RootElement.GetProperty("changes").GetProperty("distanceKm").GetDecimal().Should().Be(2.5m);
        after.RootElement.GetProperty("changes").GetProperty("distanceKm").GetDecimal().Should().Be(4.25m);
        after.RootElement.GetProperty("changedFields").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("distanceKm", "routeNote");
    }

    [Fact]
    public async Task NoChange_ReturnsSuccessWithEmptyChangedFields_NoAuditRow()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().BeEmpty();
        result.Value.MessageCode.Should().Be(RouteErrors.Msg140);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task StaleToken_ReturnsStaleVersion_NothingStored()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Handler(db, seed.Staff.Id).Handle(
            Command(seed.Route) with { DistanceKm = 9m, ConcurrencyToken = "STALE" }, default);

        result.ErrorCode.Should().Be(RouteErrors.StaleVersion);
        (await db.RouteSegments.AsNoTracking().SingleAsync(route => route.Id == seed.Route.Id)).DistanceKm.Should().Be(2.5m);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task UnknownRoute_ReturnsNotFound()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route) with { Id = 999 }, default);

        result.ErrorCode.Should().Be(RouteErrors.NotFound);
    }

    [Theory]
    [InlineData("inactiveEndpoint")]
    [InlineData("unknownEndpoint")]
    public async Task ChangedEndpointNotActive_ReturnsMsg141(string scenario)
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        if (scenario == "inactiveEndpoint") seed.C.TryDeactivate(Now);
        await db.SaveChangesAsync();
        var target = scenario == "inactiveEndpoint" ? seed.C.Id : 999;

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route) with { ToPoiId = target }, default);

        result.ErrorCode.Should().Be(RouteErrors.Msg141);
        (await db.RouteSegments.AsNoTracking().SingleAsync(route => route.Id == seed.Route.Id)).ToPoiId.Should().Be(seed.B.Id);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task OriginEqualsDestination_ReturnsMsg141()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route) with { ToPoiId = seed.A.Id }, default);

        result.ErrorCode.Should().Be(RouteErrors.Msg141);
    }

    [Fact]
    public void Validator_RejectsEstimatedDurationAbove14400Minutes_LikeCreate()
    {
        var validator = new UpdateRouteCommandValidator();
        var command = new UpdateRouteCommand
        {
            FromPoiId = 1,
            ToPoiId = 2,
            DistanceKm = 12.5m,
            EstimatedDurationMinutes = 14_401,
            TransportMode = nameof(TransportMode.Car),
            ConcurrencyToken = "TOKEN",
        };

        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == nameof(UpdateRouteCommand.EstimatedDurationMinutes) && error.ErrorCode == RouteErrors.InvalidInput);
        validator.Validate(command with { EstimatedDurationMinutes = 14_400 }).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("zeroDistance")]
    [InlineData("negativeDistance")]
    [InlineData("zeroDuration")]
    [InlineData("negativeDuration")]
    public async Task NonPositiveNumbers_ReturnMsg143(string scenario)
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        var command = scenario switch
        {
            "zeroDistance" => Command(seed.Route) with { DistanceKm = 0 },
            "negativeDistance" => Command(seed.Route) with { DistanceKm = -1 },
            "zeroDuration" => Command(seed.Route) with { EstimatedDurationMinutes = 0 },
            _ => Command(seed.Route) with { EstimatedDurationMinutes = -5 },
        };

        var result = await Handler(db, seed.Staff.Id).Handle(command, default);

        result.ErrorCode.Should().Be(RouteErrors.Msg143);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("missingFrom")]
    [InlineData("missingTo")]
    [InlineData("missingDistance")]
    [InlineData("missingDuration")]
    [InlineData("missingMode")]
    [InlineData("missingToken")]
    public async Task EmptyRequiredField_ReturnsMsg01(string scenario)
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        var command = scenario switch
        {
            "missingFrom" => Command(seed.Route) with { FromPoiId = null },
            "missingTo" => Command(seed.Route) with { ToPoiId = null },
            "missingDistance" => Command(seed.Route) with { DistanceKm = null },
            "missingDuration" => Command(seed.Route) with { EstimatedDurationMinutes = null },
            "missingMode" => Command(seed.Route) with { TransportMode = null },
            _ => Command(seed.Route) with { ConcurrencyToken = null },
        };

        var result = await Handler(db, seed.Staff.Id).Handle(command, default);

        result.ErrorCode.Should().Be(RouteErrors.Msg01);
    }

    [Fact]
    public async Task DuplicateTripleOfAnotherRoute_ReturnsDuplicateRoute()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route) with { ToPoiId = seed.C.Id }, default);

        result.ErrorCode.Should().Be(RouteErrors.DuplicateRoute);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task SameTripleOnSameRoute_IsNotDuplicate()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route) with { RouteNote = "Only the note" }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangedFields.Should().Equal("routeNote");
    }

    [Fact]
    public async Task ActiveRouteWithInactiveEndpoint_ReturnsMsg141WithCanDeactivate()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        seed.B.TryDeactivate(Now);
        await db.SaveChangesAsync();

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route) with { DistanceKm = 3m }, default);

        result.ErrorCode.Should().Be(RouteErrors.Msg141);
        result.ErrorMetadata.Should().ContainKey("canDeactivate").WhoseValue.Should().Be(true);
        (await db.RouteSegments.AsNoTracking().SingleAsync(route => route.Id == seed.Route.Id)).DistanceKm.Should().Be(2.5m);
    }

    [Fact]
    public async Task InactiveFlaggedRoute_SavesNoteEditAndKeepsFlagWhileEndpointInactive()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        await Flag(db, seed);

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route) with { RouteNote = "Needs a new endpoint" }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(nameof(RouteStatus.Inactive));
        result.Value.RequiresReview.Should().BeTrue();
        result.Value.RouteNote.Should().Be("Needs a new endpoint");
    }

    [Fact]
    public async Task InactiveFlaggedRoute_ClearsFlagAfterEndpointReplacedByActivePoi_StatusStaysInactive()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        await Flag(db, seed);
        var d = PointOfInterest.Create(PoiCategory.Create("Other", null), "Fresh", 16.3m, 108.3m, seed.Staff.Id, Now);
        db.PointsOfInterest.Add(d);
        await db.SaveChangesAsync();

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route) with { ToPoiId = d.Id }, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.RequiresReview.Should().BeFalse();
        result.Value.Status.Should().Be(nameof(RouteStatus.Inactive));
        result.Value.ChangedFields.Should().Equal("requiresReview", "toPoiId");
    }

    [Theory]
    [InlineData(UserRole.Administrator, AccountStatus.Active)]
    [InlineData(UserRole.Traveler, AccountStatus.Active)]
    [InlineData(UserRole.TourOperator, AccountStatus.Active)]
    [InlineData(UserRole.Staff, AccountStatus.Inactive)]
    [InlineData(UserRole.Staff, AccountStatus.Locked)]
    public async Task NonActiveStaff_ReturnsMsg126_NothingStored(UserRole role, AccountStatus status)
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        seed.Staff.Role = role; seed.Staff.Status = status;
        await db.SaveChangesAsync();

        var result = await Handler(db, seed.Staff.Id).Handle(Command(seed.Route) with { DistanceKm = 8m }, default);

        result.ErrorCode.Should().Be(RouteErrors.Msg126);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task SaveFailure_ReturnsMsg127_RouteAndAuditBothUnchanged()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        var command = Command(seed.Route) with { DistanceKm = 7m };
        db.SaveChangesFailureFactory = () => new DbUpdateException("Failure");

        var result = await Handler(db, seed.Staff.Id).Handle(command, default);

        result.ErrorCode.Should().Be(RouteErrors.Msg127);
        db.SaveChangesFailureFactory = null;
        (await db.RouteSegments.AsNoTracking().SingleAsync(route => route.Id == seed.Route.Id)).DistanceKm.Should().Be(2.5m);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    private static async Task Flag(TestDbContext db, Seeded seed)
    {
        seed.B.TryDeactivate(Now);
        seed.Route.DeactivateForEndpointReview(Now, "Endpoint point of interest deactivated.");
        await db.SaveChangesAsync();
    }

    private static UpdateRouteCommand Command(RouteSegment route) => new()
    {
        Id = route.Id,
        FromPoiId = route.FromPoiId,
        ToPoiId = route.ToPoiId,
        DistanceKm = route.DistanceKm,
        EstimatedDurationMinutes = route.EstimatedDurationMinutes,
        TransportMode = route.TransportMode.ToString(),
        RouteNote = route.RouteNote,
        ConcurrencyToken = RouteConcurrencyToken.Compute(route),
    };

    private static UpdateRouteCommandHandler Handler(TestDbContext db, long userId) => new(db,
        new FakeCurrentUserService { UserId = userId, Role = nameof(UserRole.Staff) },
        new FakeDateTimeProvider { UtcNow = Now });

    private static async Task<Seeded> Seed(TestDbContext db)
    {
        var staff = new User { Role = UserRole.Staff, Status = AccountStatus.Active, FullName = "Staff" };
        var category = PoiCategory.Create("Attraction", null);
        db.Users.Add(staff); db.PoiCategories.Add(category); await db.SaveChangesAsync();
        var a = PointOfInterest.Create(category, "Origin", 16m, 108m, staff.Id, Now);
        var b = PointOfInterest.Create(category, "Destination", 16.1m, 108.1m, staff.Id, Now);
        var c = PointOfInterest.Create(category, "Third", 16.2m, 108.2m, staff.Id, Now);
        db.PointsOfInterest.AddRange(a, b, c); await db.SaveChangesAsync();
        var route = RouteSegment.Create(a, b, 2.5m, 10, TransportMode.Car, null, staff.Id, Guid.NewGuid(), Now);
        var other = RouteSegment.Create(a, c, 3m, 12, TransportMode.Car, null, staff.Id, Guid.NewGuid(), Now);
        db.RouteSegments.AddRange(route, other); await db.SaveChangesAsync();
        return new Seeded(staff, a, b, c, route, other);
    }
}