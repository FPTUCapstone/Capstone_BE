using FluentAssertions;

using TripMate.Application.Features.Routes;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Routes;

public class GetRouteTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T10:00:00Z");

    [Fact]
    public async Task Returns_RouteWithTokenAndReviewFlag_ForInactiveRoute()
    {
        await using var db = TestDbContext.Create();
        var (staff, route) = await Seed(db);
        route.DeactivateForEndpointReview(Now, "Endpoint deactivated.");
        await db.SaveChangesAsync();

        var result = await Handler(db, staff.Id).Handle(new GetRouteQuery(route.Id), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(route.Id);
        result.Value.Status.Should().Be(nameof(RouteStatus.Inactive));
        result.Value.RequiresReview.Should().BeTrue();
        result.Value.ReviewFlagReason.Should().Be("Endpoint deactivated.");
        result.Value.FromPoiName.Should().Be("Origin");
        result.Value.ConcurrencyToken.Should().Be(RouteConcurrencyToken.Compute(route));
    }

    [Fact]
    public async Task Unknown_Id_ReturnsNotFound()
    {
        await using var db = TestDbContext.Create();
        var (staff, _) = await Seed(db);

        var result = await Handler(db, staff.Id).Handle(new GetRouteQuery(999), default);

        result.ErrorCode.Should().Be(RouteErrors.NotFound);
    }

    [Theory]
    [InlineData(UserRole.Administrator, AccountStatus.Active)]
    [InlineData(UserRole.Traveler, AccountStatus.Active)]
    [InlineData(UserRole.TourOperator, AccountStatus.Active)]
    [InlineData(UserRole.Staff, AccountStatus.Inactive)]
    [InlineData(UserRole.Staff, AccountStatus.Locked)]
    public async Task NonActiveStaff_ReturnsMsg126(UserRole role, AccountStatus status)
    {
        await using var db = TestDbContext.Create();
        var (staff, route) = await Seed(db);
        staff.Role = role; staff.Status = status;
        await db.SaveChangesAsync();

        var result = await Handler(db, staff.Id).Handle(new GetRouteQuery(route.Id), default);

        result.ErrorCode.Should().Be(RouteErrors.Msg126);
    }

    private static GetRouteQueryHandler Handler(TestDbContext db, long userId) => new(db,
        new FakeCurrentUserService { UserId = userId, Role = nameof(UserRole.Staff) });

    private static async Task<(User, RouteSegment)> Seed(TestDbContext db)
    {
        var staff = new User { Role = UserRole.Staff, Status = AccountStatus.Active, FullName = "Staff" };
        var category = PoiCategory.Create("Attraction", null);
        db.Users.Add(staff); db.PoiCategories.Add(category); await db.SaveChangesAsync();
        var from = PointOfInterest.Create(category, "Origin", 16m, 108m, staff.Id, Now);
        var to = PointOfInterest.Create(category, "Destination", 16.1m, 108.1m, staff.Id, Now);
        db.PointsOfInterest.AddRange(from, to); await db.SaveChangesAsync();
        var route = RouteSegment.Create(from, to, 2.5m, 10, TransportMode.Car, null, staff.Id, Guid.NewGuid(), Now);
        db.RouteSegments.Add(route); await db.SaveChangesAsync();
        return (staff, route);
    }
}
