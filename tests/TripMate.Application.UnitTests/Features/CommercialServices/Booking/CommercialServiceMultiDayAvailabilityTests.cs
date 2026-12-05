using FluentAssertions;

using Moq;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Booking;

/// <summary>
/// TM-77 finding P2-TM77-2: a multi-day Vehicle/PerDay rental must hold inventory for every day
/// it occupies, not only the day it starts.
/// </summary>
public sealed class CommercialServiceMultiDayAvailabilityTests
{
    private static readonly DateTimeOffset Day1 = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Day2 = Day1.AddDays(1);
    private static readonly DateTimeOffset Day3 = Day1.AddDays(2);

    [Fact]
    public async Task Submit_WhenDayIsHeldByAnEarlierMultiDayBooking_IsRejectedWithQuantityUnavailable()
    {
        await using var db = TestDbContext.Create();

        var providerUser = new User
        {
            FullName = "Moto Provider",
            Email = "moto@example.test",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
        };
        db.Users.Add(providerUser);
        await db.SaveChangesAsync();

        var provider = ServiceProvider.Create("Da Nang Moto", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
        provider.AssignAccount(providerUser);
        db.ServiceProviders.Add(provider);

        var category = PoiCategory.Create("Vehicle Rental", null);
        var poi = PointOfInterest.Create(category, "Rental Desk", 16.06m, 108.22m, providerUser.Id, Day1.AddDays(-30));
        db.PointsOfInterest.Add(poi);
        await db.SaveChangesAsync();

        db.ProviderPoiLinks.Add(ProviderPoiLink.Create(provider, poi));

        var service = CommercialService.Create(
            provider, CommercialService.CategoryVehicle, "Honda Vision 110cc", 150_000m,
            CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND",
            priceIncludesTax: true, refundableDepositAmount: null, coverImageUrl: null,
            attributesJson: null, lastUpdatedAtUtc: Day1.AddDays(-30), poiId: poi.Id);
        db.CommercialServices.Add(service);
        await db.SaveChangesAsync();

        db.ServiceAvailability.AddRange(
            new ServiceAvailability(service.Id, Day1, 1),
            new ServiceAvailability(service.Id, Day2, 1),
            new ServiceAvailability(service.Id, Day3, 1));
        await db.SaveChangesAsync();

        var travelerOne = new User
        {
            FullName = "Traveler One",
            Email = "traveler1@example.test",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
        };
        var travelerTwo = new User
        {
            FullName = "Traveler Two",
            Email = "traveler2@example.test",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
        };
        db.Users.AddRange(travelerOne, travelerTwo);

        var itineraryOne = Itinerary.CreateManual(travelerOne.Id, null, Itinerary.ActiveStatus, Day1.AddDays(-1));
        var itineraryTwo = Itinerary.CreateManual(travelerTwo.Id, null, Itinerary.ActiveStatus, Day1.AddDays(-1));
        db.Itineraries.AddRange(itineraryOne, itineraryTwo);
        await db.SaveChangesAsync();

        // First booking: a 3-day rental (Day1 -> Day3) already Confirmed, occupying all three days.
        var firstBooking = ServiceBooking.CreatePendingRequest(travelerOne.Id, service.Id, Day1, Day3,
            quantity: 1, estimatedAmount: 450_000m, submittedAtUtc: Day1.AddDays(-1), itineraryId: itineraryOne.Id,
            serviceOption: service.Name, specialRequest: null);
        firstBooking.SetSubmission(Guid.NewGuid(), new string('a', 64), "Traveler One", "0905123456", "traveler1@example.test");
        firstBooking.TryDecide(ServiceBooking.Confirmed, null, providerUser.Id, Day1.AddDays(-1).AddMinutes(10));
        db.ServiceBookings.Add(firstBooking);
        await db.SaveChangesAsync();

        var requestLock = new Mock<IServiceProviderRequestLock>();
        requestLock.Setup(l => l.AcquireOperationAsync(It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        requestLock.Setup(l => l.AcquireAvailabilityAsync(It.IsAny<long>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler = new CommercialServiceBookingHandler(
            db, new FakeCurrentUserService { UserId = travelerTwo.Id, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Day1.AddDays(-1) }, requestLock.Object);

        // Second booking: a single-day rental starting on Day2 — a day already held by the first
        // booking. Before the fix, CountConfirmedAsync only matched StartAtUtc == Day2 exactly, so
        // it never saw the first (Day1-starting) booking and this would wrongly succeed.
        var body = new SubmitServiceBookingBody(service.Id, Day2, Quantity: 1, "Traveler Two",
            "0905654321", "traveler2@example.test", ItineraryId: itineraryTwo.Id);
        var result = await handler.Handle(new SubmitCommercialServiceBooking(body, Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(CommercialServiceBookingHandler.QuantityUnavailable);
    }
}