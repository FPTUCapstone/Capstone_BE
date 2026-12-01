using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Routes;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Routes;

public class RouteStatusTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
    private const string Deactivate = "deactivate";
    private const string Activate = "activate";

    private sealed record Seeded(User Staff, PointOfInterest A, PointOfInterest B, RouteSegment Route);

    [Fact]
    public async Task Deactivate_SetsInactive_WritesRouteDeactivateAudit_KeepsFlag()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Run(db, seed.Staff.Id, Deactivate, seed.Route.Id, Token(seed.Route));

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(nameof(RouteStatus.Inactive));
        result.Value.MessageCode.Should().Be(RouteErrors.Msg140);
        result.Value.ChangedFields.Should().Equal("status");
        result.Value.RequiresReview.Should().BeFalse();
        var audit = await db.AuditLogs.SingleAsync();
        audit.ActionType.Should().Be(AuditActionTypes.RouteDeactivate);
        audit.AffectedEntity.Should().Be(AuditEntityTypes.RouteSegment);
        audit.AffectedEntityId.Should().Be(seed.Route.Id);
        using var before = JsonDocument.Parse(audit.BeforeData!);
        using var after = JsonDocument.Parse(audit.AfterData!);
        before.RootElement.GetProperty("changes").GetProperty("status").GetString().Should().Be("Active");
        after.RootElement.GetProperty("changes").GetProperty("status").GetString().Should().Be("Inactive");
    }

    [Fact]
    public async Task Deactivate_AlreadyInactive_ReturnsAlreadyInactive_NoSecondAudit()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        (await Run(db, seed.Staff.Id, Deactivate, seed.Route.Id, Token(seed.Route))).IsSuccess.Should().BeTrue();

        var result = await Run(db, seed.Staff.Id, Deactivate, seed.Route.Id, Token(seed.Route));

        result.ErrorCode.Should().Be(RouteErrors.AlreadyInactive);
        (await db.AuditLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Activate_ActivatesAndClearsFlag_WritesRouteActivateAudit()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        seed.Route.DeactivateForEndpointReview(Now, "Endpoint point of interest deactivated.");
        await db.SaveChangesAsync();

        var result = await Run(db, seed.Staff.Id, Activate, seed.Route.Id, Token(seed.Route));

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(nameof(RouteStatus.Active));
        result.Value.RequiresReview.Should().BeFalse();
        result.Value.ChangedFields.Should().Equal("requiresReview", "status");
        var audit = await db.AuditLogs.SingleAsync();
        audit.ActionType.Should().Be(AuditActionTypes.RouteActivate);
        audit.AffectedEntityId.Should().Be(seed.Route.Id);
    }

    [Fact]
    public async Task Activate_WithInactiveEndpoint_ReturnsMsg141_NothingStored()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        seed.Route.Deactivate();
        seed.B.TryDeactivate(Now);
        await db.SaveChangesAsync();

        var result = await Run(db, seed.Staff.Id, Activate, seed.Route.Id, Token(seed.Route));

        result.ErrorCode.Should().Be(RouteErrors.Msg141);
        (await db.RouteSegments.AsNoTracking().SingleAsync()).Status.Should().Be(RouteStatus.Inactive);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Activate_AlreadyActive_ReturnsAlreadyActive()
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Run(db, seed.Staff.Id, Activate, seed.Route.Id, Token(seed.Route));

        result.ErrorCode.Should().Be(RouteErrors.AlreadyActive);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(Deactivate)]
    [InlineData(Activate)]
    public async Task StaleToken_ReturnsStaleVersion(string action)
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        if (action == Activate) { seed.Route.Deactivate(); await db.SaveChangesAsync(); }

        var result = await Run(db, seed.Staff.Id, action, seed.Route.Id, "STALE");

        result.ErrorCode.Should().Be(RouteErrors.StaleVersion);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(Deactivate)]
    [InlineData(Activate)]
    public async Task NotFound_ForBoth(string action)
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Run(db, seed.Staff.Id, action, 999, "ANY");

        result.ErrorCode.Should().Be(RouteErrors.NotFound);
    }

    [Theory]
    [InlineData(Deactivate)]
    [InlineData(Activate)]
    public async Task MissingToken_ReturnsMsg01(string action)
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);

        var result = await Run(db, seed.Staff.Id, action, seed.Route.Id, null);

        result.ErrorCode.Should().Be(RouteErrors.Msg01);
    }

    [Theory]
    [InlineData(Deactivate, UserRole.Administrator, AccountStatus.Active)]
    [InlineData(Deactivate, UserRole.Traveler, AccountStatus.Active)]
    [InlineData(Deactivate, UserRole.Staff, AccountStatus.Locked)]
    [InlineData(Activate, UserRole.TourOperator, AccountStatus.Active)]
    [InlineData(Activate, UserRole.Staff, AccountStatus.Inactive)]
    public async Task NonActiveStaff_ReturnsMsg126_ForBoth(string action, UserRole role, AccountStatus status)
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        seed.Staff.Role = role; seed.Staff.Status = status;
        await db.SaveChangesAsync();

        var result = await Run(db, seed.Staff.Id, action, seed.Route.Id, Token(seed.Route));

        result.ErrorCode.Should().Be(RouteErrors.Msg126);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(Deactivate)]
    [InlineData(Activate)]
    public async Task SaveFailure_ReturnsMsg127_StatusAndAuditUnchanged(string action)
    {
        await using var db = TestDbContext.Create();
        var seed = await Seed(db);
        if (action == Activate) { seed.Route.Deactivate(); await db.SaveChangesAsync(); }
        var token = Token(seed.Route);
        var original = seed.Route.Status;
        db.SaveChangesFailureFactory = () => new DbUpdateException("Failure");

        var result = await Run(db, seed.Staff.Id, action, seed.Route.Id, token);

        result.ErrorCode.Should().Be(RouteErrors.Msg127);
        db.SaveChangesFailureFactory = null;
        (await db.RouteSegments.AsNoTracking().SingleAsync()).Status.Should().Be(original);
        (await db.AuditLogs.CountAsync()).Should().Be(0);
    }

    private static string Token(RouteSegment route) => RouteConcurrencyToken.Compute(route);

    private static Task<Result<RouteDto>> Run(TestDbContext db, long staffId, string action, long routeId, string? token)
    {
        var user = new FakeCurrentUserService { UserId = staffId, Role = nameof(UserRole.Staff) };
        var clock = new FakeDateTimeProvider { UtcNow = Now };
        return action == Deactivate
            ? new DeactivateRouteCommandHandler(db, user, clock).Handle(new DeactivateRouteCommand(routeId, token), default)
            : new ActivateRouteCommandHandler(db, user, clock).Handle(new ActivateRouteCommand(routeId, token), default);
    }

    private static async Task<Seeded> Seed(TestDbContext db)
    {
        var staff = new User { Role = UserRole.Staff, Status = AccountStatus.Active, FullName = "Staff" };
        var category = PoiCategory.Create("Attraction", null);
        db.Users.Add(staff); db.PoiCategories.Add(category); await db.SaveChangesAsync();
        var a = PointOfInterest.Create(category, "Origin", 16m, 108m, staff.Id, Now);
        var b = PointOfInterest.Create(category, "Destination", 16.1m, 108.1m, staff.Id, Now);
        db.PointsOfInterest.AddRange(a, b); await db.SaveChangesAsync();
        var route = RouteSegment.Create(a, b, 2.5m, 10, TransportMode.Car, null, staff.Id, Guid.NewGuid(), Now);
        db.RouteSegments.Add(route); await db.SaveChangesAsync();
        return new Seeded(staff, a, b, route);
    }
}
