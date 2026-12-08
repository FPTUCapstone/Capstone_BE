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
}