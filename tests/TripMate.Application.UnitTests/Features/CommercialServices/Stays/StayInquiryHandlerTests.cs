using FluentAssertions;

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