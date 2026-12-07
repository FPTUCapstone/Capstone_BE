using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Features.CommercialServices.Stays;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Stays;

/// <summary>Production report: a traveler claimed ownership of a POI while it was still
/// categorized as accommodation; staff approved the claim after the POI had been
/// recategorized as Restaurant. RequestStayOwnership only checks eligibility at submit
/// time, so ReviewStayOwnership must re-check it at approval time too.</summary>
public sealed class StayOwnershipHandlerTests
{
    private static StayOwnershipHandler Handler(TestDbContext db, long userId) =>
        new(db, new FakeCurrentUserService { UserId = userId }, new FakeDateTimeProvider(), Mock.Of<IServiceProviderRequestLock>());

    private static async Task<(TestDbContext Db, User Applicant, User Staff, StayOwnershipClaim Claim)> SeedPendingClaimAsync(
        string poiCategoryAtApproval)
    {
        var db = TestDbContext.Create();
        var applicant = new User
        {
            FullName = "Applicant",
            Email = "applicant@example.test",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            EmailVerifiedAtUtc = DateTimeOffset.UtcNow,
        };
        var staff = new User
        {
            FullName = "Staff",
            Email = "staff@example.test",
            Role = UserRole.Staff,
            Status = AccountStatus.Active,
        };
        db.Users.AddRange(applicant, staff);

        var category = PoiCategory.Create(poiCategoryAtApproval, null);
        var poi = PointOfInterest.Create(category, "Disputed venue", 16.07m, 108.22m, applicant.Id, DateTimeOffset.UtcNow);
        db.PointsOfInterest.Add(poi);
        await db.SaveChangesAsync();

        var claim = new StayOwnershipClaim(poi.Id, applicant.Id, "Giấy phép kinh doanh", DateTimeOffset.UtcNow);
        db.StayOwnershipClaims.Add(claim);
        await db.SaveChangesAsync();

        return (db, applicant, staff, claim);
    }

    [Fact]
    public async Task ReviewStayOwnership_WhenPoiStillAccommodationAtApproval_Approves()
    {
        var (db, _, staff, claim) = await SeedPendingClaimAsync("lưu trú");

        var result = await Handler(db, staff.Id).Handle(new ReviewStayOwnership(claim.Id, Approved: true, "Hợp lệ"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await db.ProviderPoiLinks.AnyAsync(link => link.PointOfInterestId == claim.PoiId, CancellationToken.None))
            .Should().BeTrue();
    }

    [Fact]
    public async Task ReviewStayOwnership_WhenPoiRecategorizedAwayFromAccommodationBeforeApproval_RejectsAndLinksNothing()
    {
        var (db, _, staff, claim) = await SeedPendingClaimAsync("Ẩm thực");

        var result = await Handler(db, staff.Id).Handle(new ReviewStayOwnership(claim.Id, Approved: true, "Hợp lệ"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("Stay.NotFound");
        (await db.ProviderPoiLinks.AnyAsync(link => link.PointOfInterestId == claim.PoiId, CancellationToken.None))
            .Should().BeFalse("a Restaurant POI must never end up linked to a Hotel provider through a stale claim");
    }
}
