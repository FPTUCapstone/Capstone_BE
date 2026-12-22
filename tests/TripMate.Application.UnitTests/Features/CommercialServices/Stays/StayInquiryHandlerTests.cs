using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Features.CommercialServices.Stays;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Stays;

/// <summary>TM-77 finding P2-TM77-3 (backend): Guests/stay-length upper bounds and the
/// Active/MustChangePassword re-check on the read paths.</summary>
public sealed class StayInquiryHandlerTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static StayInquiryHandler Handler(TestDbContext db, long userId) =>
        new(db, new FakeCurrentUserService { UserId = userId }, new FakeDateTimeProvider(), Mock.Of<IServiceProviderRequestLock>());

    [Theory]
    [InlineData(51, 2)]
    [InlineData(1, 31)]
    public async Task SubmitStayInquiry_WhenGuestsOrNightsExceedTheUpperBound_ReturnsInvalid(int guests, int nights)
    {
        await using var db = TestDbContext.Create();
        var traveler = new User
        {
            FullName = "Traveler",
            Email = "traveler@example.test",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
        };
        db.Users.Add(traveler);
        await db.SaveChangesAsync();

        var body = new StayInquiryBody(
            PoiId: 1, Arrival: Today.AddDays(1), Departure: Today.AddDays(1 + nights),
            Guests: guests, ContactName: "Traveler", Contact: "traveler@example.test", Note: null, ItineraryId: 1);

        var result = await Handler(db, traveler.Id).Handle(new SubmitStayInquiry(body, Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("Stay.InvalidInput");
    }

    [Fact]
    public async Task ListStayFacilities_WhenProviderActorIsLocked_ReturnsForbidden()
    {
        await using var db = TestDbContext.Create();
        var lockedProvider = new User
        {
            FullName = "Locked Provider",
            Email = "locked@example.test",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Locked,
        };
        db.Users.Add(lockedProvider);
        await db.SaveChangesAsync();

        var result = await Handler(db, lockedProvider.Id).Handle(
            new ListStayFacilities(ItineraryId: null, Query: null, BeforeId: null, Provider: true), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("Stay.Forbidden");
    }

    /// <summary>
    /// An accommodation POI with no StayListing row at all (never published, never opted into
    /// inquiries) must still count as a public stay POI for route-planning purposes (TM-77
    /// canUseStartPoint) — only a POI that lost accommodation eligibility should be hidden,
    /// not every accommodation POI without a listing.
    /// </summary>
    [Fact]
    public async Task Accommodation_poi_without_any_stay_listing_still_counts_as_public()
    {
        await using var db = TestDbContext.Create();
        var provider = new User
        {
            FullName = "Hotel Owner",
            Email = "hotelowner@example.test",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
        };
        db.Users.Add(provider);
        var serviceProvider = ServiceProvider.Create("Hotel Co", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
        serviceProvider.AssignAccount(provider);
        db.ServiceProviders.Add(serviceProvider);

        var hotelCategory = PoiCategory.Create("Hotel", null);
        db.PoiCategories.Add(hotelCategory);
        var hotel = PointOfInterest.Create(hotelCategory, "Unlisted Hotel", 16, 108, provider.Id, DateTimeOffset.UtcNow);
        db.PointsOfInterest.Add(hotel);
        await db.SaveChangesAsync();
        db.ProviderPoiLinks.Add(ProviderPoiLink.Create(serviceProvider, hotel));
        await db.SaveChangesAsync();

        var publicListings = await Handler(db, 0).Handle(
            new ListStayFacilities(ItineraryId: null, Query: null, BeforeId: null, Provider: false), CancellationToken.None);
        publicListings.IsSuccess.Should().BeTrue();
        publicListings.Value!.Should().Contain(item => item.PoiId == hotel.Id);
    }

    /// <summary>
    /// Reproduces the production gap flagged in the PR #294 code review: a stay profile
    /// published while its POI still qualified as accommodation keeps accepting new inquiries,
    /// and stays publicly listed, even after the POI no longer qualifies (e.g. a restaurant
    /// that was linked as a hotel stay before the ownership review tightened eligibility).
    /// </summary>
    [Fact]
    public async Task Stay_profile_that_lost_accommodation_eligibility_is_hidden_and_rejects_new_inquiries()
    {
        await using var db = TestDbContext.Create();
        var provider = new User
        {
            FullName = "Restaurant Owner",
            Email = "owner@example.test",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
        };
        var traveler = new User
        {
            FullName = "Traveler",
            Email = "traveler2@example.test",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
        };
        db.Users.AddRange(provider, traveler);

        var serviceProvider = ServiceProvider.Create("Restaurant Co", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
        serviceProvider.AssignAccount(provider);
        db.ServiceProviders.Add(serviceProvider);

        var foodCategory = PoiCategory.Create("Ẩm thực", null);
        db.PoiCategories.Add(foodCategory);
        var restaurant = PointOfInterest.Create(foodCategory, "Legacy Riverside Restaurant", 16, 108, provider.Id,
            DateTimeOffset.UtcNow);
        db.PointsOfInterest.Add(restaurant);
        await db.SaveChangesAsync();

        db.ProviderPoiLinks.Add(ProviderPoiLink.Create(serviceProvider, restaurant));
        var listing = new StayListing(restaurant.Id);
        listing.Update("Mô tả cũ", published: true, acceptingRequests: true);
        db.StayListings.Add(listing);
        await db.SaveChangesAsync();

        var publicListings = await Handler(db, traveler.Id).Handle(
            new ListStayFacilities(ItineraryId: null, Query: null, BeforeId: null, Provider: false), CancellationToken.None);
        publicListings.IsSuccess.Should().BeTrue();
        publicListings.Value!.Should().NotContain(item => item.PoiId == restaurant.Id);

        var body = new StayInquiryBody(
            PoiId: restaurant.Id, Arrival: Today.AddDays(1), Departure: Today.AddDays(2),
            Guests: 2, ContactName: "Traveler", Contact: "traveler2@example.test", Note: null, ItineraryId: null);
        var inquiry = await Handler(db, traveler.Id).Handle(new SubmitStayInquiry(body, Guid.NewGuid()), CancellationToken.None);
        inquiry.IsFailure.Should().BeTrue();
        inquiry.ErrorCode.Should().Be(StayInquiryHandler.FacilityClosedCode);
    }

    [Fact]
    public async Task GetStayInquiry_WhenActorMustChangePassword_ReturnsForbidden()
    {
        await using var db = TestDbContext.Create();
        var provider = new User
        {
            FullName = "Onboarding Provider",
            Email = "onboarding@example.test",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
            MustChangePassword = true,
        };
        db.Users.Add(provider);
        await db.SaveChangesAsync();

        var result = await Handler(db, provider.Id).Handle(new GetStayInquiry(1, Provider: true), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("Stay.Forbidden");
    }

    [Fact]
    public async Task ListStayFacilities_WhenFilteredByAcceptingRequests_FindsOpenStaysBeyondFirstPage()
    {
        await using var db = TestDbContext.Create();
        var activeOwner = new User
        {
            FullName = "Active Hotel Owner",
            Email = "active-hotel@example.test",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
        };
        var lockedOwner = new User
        {
            FullName = "Locked Hotel Owner",
            Email = "locked-hotel@example.test",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Locked,
        };
        db.Users.AddRange(activeOwner, lockedOwner);

        var activeProvider = ServiceProvider.Create("A25 Hotel", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
        activeProvider.AssignAccount(activeOwner);
        var lockedProvider = ServiceProvider.Create("Locked Hotel", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
        lockedProvider.AssignAccount(lockedOwner);
        db.ServiceProviders.AddRange(activeProvider, lockedProvider);

        var hotelCategory = PoiCategory.Create("Hotel", null);
        db.PoiCategories.Add(hotelCategory);
        var openStay = PointOfInterest.Create(hotelCategory, "A25 Hotel Da Nang", 16.07m, 108.21m, activeOwner.Id, DateTimeOffset.UtcNow);
        var lockedStay = PointOfInterest.Create(hotelCategory, "Locked Provider Stay", 16.06m, 108.22m, lockedOwner.Id, DateTimeOffset.UtcNow);
        db.PointsOfInterest.AddRange(openStay, lockedStay);

        // Add 32 newer non-accepting stays so openStay falls outside the unfiltered first page (30 rows).
        for (var i = 1; i <= 32; i++)
        {
            db.PointsOfInterest.Add(PointOfInterest.Create(
                hotelCategory, $"Unlisted Stay {i}", 16.05m, 108.20m, activeOwner.Id, DateTimeOffset.UtcNow));
        }

        await db.SaveChangesAsync();

        db.ProviderPoiLinks.AddRange(
            ProviderPoiLink.Create(activeProvider, openStay),
            ProviderPoiLink.Create(lockedProvider, lockedStay));
        var openListing = new StayListing(openStay.Id);
        openListing.Update("Open stay", published: true, acceptingRequests: true);
        var lockedListing = new StayListing(lockedStay.Id);
        lockedListing.Update("Locked stay", published: true, acceptingRequests: true);
        db.StayListings.AddRange(openListing, lockedListing);
        await db.SaveChangesAsync();

        var unfiltered = await Handler(db, 0).Handle(
            new ListStayFacilities(null, null, null, Provider: false), CancellationToken.None);
        unfiltered.IsSuccess.Should().BeTrue();
        unfiltered.Value!.Should().HaveCount(30);
        unfiltered.Value!.Should().NotContain(item => item.PoiId == openStay.Id);

        var openOnly = await Handler(db, 0).Handle(
            new ListStayFacilities(null, null, null, Provider: false, AcceptingRequests: true), CancellationToken.None);
        openOnly.IsSuccess.Should().BeTrue();
        openOnly.Value!.Should().ContainSingle(item => item.PoiId == openStay.Id && item.AcceptingRequests);

        var closedOnly = await Handler(db, 0).Handle(
            new ListStayFacilities(null, null, null, Provider: false, AcceptingRequests: false), CancellationToken.None);
        closedOnly.IsSuccess.Should().BeTrue();
        closedOnly.Value!.Should().NotContain(item => item.PoiId == openStay.Id);
        closedOnly.Value!.Should().OnlyContain(item => !item.AcceptingRequests);
    }

    [Fact]
    public async Task ListStayFacilities_WhenAcceptingRequestsCombinedWithBeforeId_PagesMatchingStays()
    {
        await using var db = TestDbContext.Create();
        var owner = new User
        {
            FullName = "Multi Hotel Owner",
            Email = "multi-hotel@example.test",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
        };
        db.Users.Add(owner);
        var provider = ServiceProvider.Create("Coastal Stays", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
        provider.AssignAccount(owner);
        db.ServiceProviders.Add(provider);

        var hotelCategory = PoiCategory.Create("Hotel", null);
        db.PoiCategories.Add(hotelCategory);
        var stay1 = PointOfInterest.Create(hotelCategory, "Stay One", 16.05m, 108.20m, owner.Id, DateTimeOffset.UtcNow);
        var unlisted = PointOfInterest.Create(hotelCategory, "Stay Unlisted", 16.05m, 108.20m, owner.Id, DateTimeOffset.UtcNow);
        var stay2 = PointOfInterest.Create(hotelCategory, "Stay Two", 16.06m, 108.21m, owner.Id, DateTimeOffset.UtcNow);
        var stay3 = PointOfInterest.Create(hotelCategory, "Stay Three", 16.07m, 108.22m, owner.Id, DateTimeOffset.UtcNow);
        db.PointsOfInterest.AddRange(stay1, unlisted, stay2, stay3);
        await db.SaveChangesAsync();

        foreach (var open in new[] { stay1, stay2, stay3 })
        {
            db.ProviderPoiLinks.Add(ProviderPoiLink.Create(provider, open));
            var listing = new StayListing(open.Id);
            listing.Update("Open", published: true, acceptingRequests: true);
            db.StayListings.Add(listing);
        }

        await db.SaveChangesAsync();

        var page = await Handler(db, 0).Handle(
            new ListStayFacilities(null, null, BeforeId: stay3.Id, Provider: false, AcceptingRequests: true), CancellationToken.None);

        page.IsSuccess.Should().BeTrue();
        page.Value!.Select(item => item.PoiId).Should().Equal(stay2.Id, stay1.Id);
    }
}