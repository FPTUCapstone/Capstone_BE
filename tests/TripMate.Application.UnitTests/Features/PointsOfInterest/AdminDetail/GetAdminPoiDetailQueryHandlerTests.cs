using FluentAssertions;

using TripMate.Application.Features.PointsOfInterest.AdminDetail;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.Features.PointsOfInterest.PoiUpdateTestSeeds;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.AdminDetail;

public class GetAdminPoiDetailQueryHandlerTests
{
    [Theory]
    [InlineData(UserRole.Staff)]
    [InlineData(UserRole.Administrator)]
    public async Task Handle_StaffAndAdministrator_ReturnDetail(UserRole role)
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, role);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var handler = new GetAdminPoiDetailQueryHandler(db, new FakeCurrentUserService { UserId = actor.Id });

        var result = await handler.Handle(new GetAdminPoiDetailQuery(poi.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(poi.Id);
        result.Value.Name.Should().Be("My Khe Beach");
        result.Value.Status.Should().Be(PointOfInterestStatus.Active);
    }

    [Theory]
    [InlineData(UserRole.Traveler, AccountStatus.Active)]
    [InlineData(UserRole.TourOperator, AccountStatus.Active)]
    [InlineData(UserRole.Staff, AccountStatus.Locked)]
    [InlineData(UserRole.Administrator, AccountStatus.Locked)]
    public async Task Handle_TravelerTourOperatorOrNonActiveStaff_ReturnsAccessRequired(
        UserRole role, AccountStatus status)
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, role, status);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var handler = new GetAdminPoiDetailQueryHandler(db, new FakeCurrentUserService { UserId = actor.Id });

        var result = await handler.Handle(new GetAdminPoiDetailQuery(poi.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ManagedPoiErrors.AccessRequired);
        result.ErrorMessage.Should().Be(PoiDeactivationErrors.Msg126Message);
    }

    [Theory]
    [InlineData(UserRole.Traveler, AccountStatus.Active)]
    [InlineData(UserRole.TourOperator, AccountStatus.Active)]
    [InlineData(UserRole.Staff, AccountStatus.Locked)]
    [InlineData(UserRole.Staff, AccountStatus.Inactive)]
    [InlineData(UserRole.Administrator, AccountStatus.Locked)]
    [InlineData(UserRole.Administrator, AccountStatus.Inactive)]
    public async Task Handle_NoPermissionAndMissingPoi_ReturnsAccessRequiredNotNotFound(
        UserRole role, AccountStatus status)
    {
        // Spec 5.2 evaluation order: the access check comes before the POI lookup (no existence leak).
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, role, status);
        var handler = new GetAdminPoiDetailQueryHandler(db, new FakeCurrentUserService { UserId = actor.Id });

        var result = await handler.Handle(new GetAdminPoiDetailQuery(987654), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ManagedPoiErrors.AccessRequired);
        result.ErrorMessage.Should().Be(PoiDeactivationErrors.Msg126Message);
    }

    [Fact]
    public async Task Handle_NoUser_ReturnsAccessRequired()
    {
        await using var db = TestDbContext.Create();
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "My Khe Beach", category.Id);
        var handler = new GetAdminPoiDetailQueryHandler(db, new FakeCurrentUserService());

        var result = await handler.Handle(new GetAdminPoiDetailQuery(poi.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ManagedPoiErrors.AccessRequired);
        result.ErrorMessage.Should().Be(PoiDeactivationErrors.Msg126Message);
    }

    [Fact]
    public async Task Handle_MissingPoi_ReturnsPoiNotFound()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Staff);
        var handler = new GetAdminPoiDetailQueryHandler(db, new FakeCurrentUserService { UserId = actor.Id });

        var result = await handler.Handle(new GetAdminPoiDetailQuery(987654), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(PoiErrorCodes.NotFound);
        result.ErrorMessage.Should().Be(PoiErrorMessages.NotFound);
    }

    [Fact]
    public async Task Handle_InactivePoi_ReturnsDetailWithInactiveStatus()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedUser(db, UserRole.Administrator);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "Closed Beach", category.Id, status: PointOfInterestStatus.Inactive);
        var handler = new GetAdminPoiDetailQueryHandler(db, new FakeCurrentUserService { UserId = actor.Id });

        var result = await handler.Handle(new GetAdminPoiDetailQuery(poi.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(PointOfInterestStatus.Inactive);
    }
}