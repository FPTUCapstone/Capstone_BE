using FluentAssertions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.PointsOfInterest.AdminDetail;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.Features.PointsOfInterest.PoiUpdateTestSeeds;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.AdminDetail;

public class AdminPoiDetailReaderTests
{
    [Fact]
    public async Task ReadAsync_ReturnsFullDetail()
    {
        await using var db = TestDbContext.Create();
        var category = await SeedCategory(db, "Beach");
        var tagB = await SeedTag(db, "b-tag");
        var tagA = await SeedTag(db, "a-tag");
        var hours = new[]
        {
            PoiOpeningHour.Create(3, new TimeOnly(9, 0), new TimeOnly(17, 0), false),
            PoiOpeningHour.Create(0, new TimeOnly(8, 0), new TimeOnly(18, 0), false),
            PoiOpeningHour.Create(6, null, null, true),
        };
        var poi = await SeedPoi(db, "My Khe Beach", category.Id, hours, [tagB.Id, tagA.Id]);

        var detail = await AdminPoiDetailReader.ReadAsync(db, poi.Id, CancellationToken.None);

        detail.Should().NotBeNull();
        detail!.Id.Should().Be(poi.Id);
        detail.Name.Should().Be("My Khe Beach");
        detail.CategoryId.Should().Be(category.Id);
        detail.CategoryName.Should().Be("Beach");
        detail.Latitude.Should().Be(poi.Latitude);
        detail.Longitude.Should().Be(poi.Longitude);
        detail.Status.Should().Be(PointOfInterestStatus.Active);
        detail.OpeningHours.Select(h => h.DayOfWeek).Should().Equal(0, 3, 6);
        detail.OpeningHours.Last().IsClosed.Should().BeTrue();
        detail.TagIds.Should().Equal(new[] { tagA.Id, tagB.Id }.Order());
        detail.CreatedAtUtc.Should().Be(poi.CreatedAtUtc);
        detail.UpdatedAtUtc.Should().Be(poi.UpdatedAtUtc);
        detail.References.HasActiveReferences.Should().BeFalse();
        detail.CommercialLinks.Should().Be(new AdminPoiCommercialLinksDto(false, 0));
    }

    [Fact]
    public async Task ReadAsync_Missing_ReturnsNull()
    {
        await using var db = TestDbContext.Create();

        var detail = await AdminPoiDetailReader.ReadAsync(db, 999, CancellationToken.None);

        detail.Should().BeNull();
    }

    [Fact]
    public async Task ReadAsync_InactivePoi_StillReturned()
    {
        await using var db = TestDbContext.Create();
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "Closed Beach", category.Id, status: PointOfInterestStatus.Inactive);

        var detail = await AdminPoiDetailReader.ReadAsync(db, poi.Id, CancellationToken.None);

        detail.Should().NotBeNull();
        detail!.Status.Should().Be(PointOfInterestStatus.Inactive);
    }

    [Fact]
    public async Task ReadAsync_CountsReferences()
    {
        await using var db = TestDbContext.Create();
        var admin = await SeedUser(db, UserRole.Administrator);
        var category = await SeedCategory(db, "Beach");
        var poi = await SeedPoi(db, "Busy Beach", category.Id);
        await SeedReferences(db, poi.Id, itineraries: 1, routes: 1, pendingBookings: 1);

        var detail = await AdminPoiDetailReader.ReadAsync(db, poi.Id, CancellationToken.None);

        detail.Should().NotBeNull();
        detail!.References.ActiveItinerariesCount.Should().Be(1);
        detail.References.ActiveRoutesCount.Should().Be(1);
        detail.References.OpenCommercialBookingsCount.Should().Be(1);
        detail.References.HasActiveReferences.Should().BeTrue();
        var preview = await new GetPoiDeactivationReferencesQueryHandler(db, new StubCurrentUser(admin.Id))
            .Handle(new GetPoiDeactivationReferencesQuery(poi.Id), CancellationToken.None);
        preview.IsSuccess.Should().BeTrue();
        detail.References.ReferenceSnapshotToken.Should().Be(preview.Value.ReferenceSnapshotToken);
    }

    [Fact]
    public async Task ReadAsync_ReportsCommercialLinks()
    {
        await using var db = TestDbContext.Create();
        var category = await SeedCategory(db, "Hotel");
        var linked = await SeedPoi(db, "Linked", category.Id);
        var plain = await SeedPoi(db, "Plain", category.Id);
        await SeedProviderLink(db, linked.Id, serviceCount: 2);

        var withLink = await AdminPoiDetailReader.ReadAsync(db, linked.Id, CancellationToken.None);
        var without = await AdminPoiDetailReader.ReadAsync(db, plain.Id, CancellationToken.None);

        withLink!.CommercialLinks.Should().Be(new AdminPoiCommercialLinksDto(true, 2));
        without!.CommercialLinks.Should().Be(new AdminPoiCommercialLinksDto(false, 0));
    }

    [Theory]
    [InlineData(UserRole.Staff, AccountStatus.Active, true)]
    [InlineData(UserRole.Administrator, AccountStatus.Active, true)]
    [InlineData(UserRole.Traveler, AccountStatus.Active, false)]
    [InlineData(UserRole.TourOperator, AccountStatus.Active, false)]
    [InlineData(UserRole.Staff, AccountStatus.PendingEmailVerification, false)]
    [InlineData(UserRole.Staff, AccountStatus.Locked, false)]
    [InlineData(UserRole.Staff, AccountStatus.PendingApproval, false)]
    [InlineData(UserRole.Staff, AccountStatus.Rejected, false)]
    [InlineData(UserRole.Staff, AccountStatus.Inactive, false)]
    [InlineData(UserRole.Staff, AccountStatus.PendingContractSignature, false)]
    [InlineData(UserRole.Administrator, AccountStatus.PendingEmailVerification, false)]
    [InlineData(UserRole.Administrator, AccountStatus.Locked, false)]
    [InlineData(UserRole.Administrator, AccountStatus.PendingApproval, false)]
    [InlineData(UserRole.Administrator, AccountStatus.Rejected, false)]
    [InlineData(UserRole.Administrator, AccountStatus.Inactive, false)]
    [InlineData(UserRole.Administrator, AccountStatus.PendingContractSignature, false)]
    public async Task IsActiveStaffOrAdministratorAsync_ChecksRoleAndStatus(
        UserRole role, AccountStatus status, bool expected)
    {
        await using var db = TestDbContext.Create();
        var user = await SeedUser(db, role, status);

        var allowed = await PoiManagementActor.IsActiveStaffOrAdministratorAsync(db, user.Id, CancellationToken.None);

        allowed.Should().Be(expected);
    }

    [Fact]
    public async Task IsActiveStaffOrAdministratorAsync_UnknownUser_ReturnsFalse()
    {
        await using var db = TestDbContext.Create();

        var allowed = await PoiManagementActor.IsActiveStaffOrAdministratorAsync(db, 12345, CancellationToken.None);

        allowed.Should().BeFalse();
    }

    private sealed class StubCurrentUser(long userId) : ICurrentUserService
    {
        public long? UserId => userId;
        public string? Role => nameof(UserRole.Administrator);
    }
}