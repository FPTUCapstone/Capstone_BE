using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

/// <summary>
/// TM-253: once the provider accepts, the traveler's booking carries everything needed to go and collect the service
/// (where, whom to call, what to bring, what is paid and what is left), while the provider contact stays hidden before.
/// </summary>
public sealed partial class CommercialServiceBookingHandlerTests
{
    [Fact]
    public async Task Accepted_booking_carries_the_confirmation_details()
    {
        await using var fixture = await Fixture.Create();
        var service = await AddServiceWithTermsAsync(fixture);
        var bookingId = await AcceptAsync(fixture, service);

        var view = await View(fixture, bookingId);

        view.Status.Should().Be(ServiceBooking.AwaitingPayment);
        view.ProviderContactPhone.Should().Be("0905123456");
        view.ProviderContactEmail.Should().Be("partner@uat.test");
        view.PickupOrArrivalInstructions.Should().Be("Nhận phòng tại quầy lễ tân, mang CCCD.");
        view.CancellationPolicySummary.Should().Be("Miễn phí hủy trước 48 giờ.");
        view.RefundableDepositAmount.Should().Be(500_000m);
        view.LocationAddress.Should().Be("12 Võ Nguyên Giáp, Sơn Trà");
        view.LocationLatitude.Should().Be(16.05m);
        view.LocationLongitude.Should().Be(108.24m);
        view.ContactName.Should().Be("Traveler");
        view.ContactPhone.Should().Be("0905123456");
        view.ContactEmail.Should().Be("traveler@uat.test");
    }

    [Fact]
    public async Task Confirmed_booking_keeps_the_provider_contact()
    {
        await using var fixture = await Fixture.Create();
        var service = await AddServiceWithTermsAsync(fixture);
        var bookingId = await ConfirmPaidAsync(fixture, service);

        var view = await View(fixture, bookingId);

        view.Status.Should().Be(ServiceBooking.Confirmed);
        view.ProviderContactPhone.Should().Be("0905123456");
        view.ProviderContactEmail.Should().Be("partner@uat.test");
    }

    [Fact]
    public async Task Provider_contact_stays_hidden_until_the_provider_accepts()
    {
        await using var fixture = await Fixture.Create();
        var service = await AddServiceWithTermsAsync(fixture);
        fixture.SetActor(TravelerId, nameof(UserRole.Traveler));
        fixture.Database.ChangeTracker.Clear();
        var body = new SubmitServiceBookingBody(service.Id, CheckIn, 1, "Traveler", "0905123456", "traveler@uat.test",
            "Cho tôi phòng tầng cao", EndsAt: CheckOut);
        var submitted = await fixture.BookingHandler().Handle(new SubmitCommercialServiceBooking(body, Guid.NewGuid()), default);
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);

        var pending = await View(fixture, submitted.Value.Id);

        pending.Status.Should().Be(ServiceBooking.PendingConfirmation);
        pending.ProviderContactPhone.Should().BeNull();
        pending.ProviderContactEmail.Should().BeNull();
        // Public service terms and the traveler's own data are not secret.
        pending.PickupOrArrivalInstructions.Should().Be("Nhận phòng tại quầy lễ tân, mang CCCD.");
        pending.ContactPhone.Should().Be("0905123456");
        pending.SpecialRequest.Should().Be("Cho tôi phòng tầng cao");
    }

    [Fact]
    public async Task Provider_contact_stays_hidden_after_a_rejection()
    {
        await using var fixture = await Fixture.Create();
        var service = await AddServiceWithTermsAsync(fixture);
        var submitted = await Submit(fixture, service.Id, CheckIn, CheckOut);
        var booking = await fixture.Database.ServiceBookings.SingleAsync(item => item.Id == submitted.Value.Id);
        booking.TryDecide(ServiceBooking.Rejected, "Hết phòng", ProviderUserId, Now).Should().BeTrue();
        await fixture.Database.SaveChangesAsync();
        fixture.Database.ChangeTracker.Clear();

        var rejected = await View(fixture, booking.Id);

        rejected.Status.Should().Be(ServiceBooking.Rejected);
        rejected.ProviderContactPhone.Should().BeNull();
        rejected.ProviderContactEmail.Should().BeNull();
    }

    [Fact]
    public async Task Service_without_a_place_has_no_coordinates_but_keeps_its_location_label()
    {
        await using var fixture = await Fixture.Create();
        var provider = await AddProviderAsync(fixture, CommercialService.CategoryVehicle, channelReady: false);
        var vehicle = CommercialService.Create(provider, CommercialService.CategoryVehicle, "Honda Vision", 200_000m,
            CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true, 500_000m, null, null,
            Now, fulfilmentLocationLabel: "25 Trần Phú, Hải Châu");
        fixture.Database.CommercialServices.Add(vehicle);
        await fixture.Database.SaveChangesAsync();
        var startsAt = DateTimeOffset.Parse("2026-12-10T01:00:00Z");
        foreach (var day in new[] { startsAt, startsAt.AddDays(1) })
            fixture.Database.ServiceAvailability.Add(new ServiceAvailability(vehicle.Id, day, 5));
        await fixture.Database.SaveChangesAsync();
        var submitted = await Submit(fixture, vehicle.Id, startsAt, startsAt.AddDays(1));
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);

        var view = await View(fixture, submitted.Value.Id);

        view.FulfilmentLocationLabel.Should().Be("25 Trần Phú, Hải Châu");
        view.LocationLatitude.Should().BeNull();
        view.LocationLongitude.Should().BeNull();
        view.LocationAddress.Should().BeNull();
        view.RefundableDepositAmount.Should().Be(500_000m);
    }

    private static async Task<CommercialService> AddServiceWithTermsAsync(Fixture fixture)
    {
        var provider = await AddProviderAsync(fixture, CommercialService.CategoryHotel, channelReady: true);
        var poi = PointOfInterest.Create(PoiCategory.Create("Hotel", null), "Bien Xanh Resort", 16.05m, 108.24m,
            ProviderUserId, Now, address: "12 Võ Nguyên Giáp, Sơn Trà");
        fixture.Database.PointsOfInterest.Add(poi);
        await fixture.Database.SaveChangesAsync();
        fixture.Database.Set<ProviderPoiLink>().Add(ProviderPoiLink.Create(provider, poi));
        var service = CommercialService.Create(provider, CommercialService.CategoryHotel, "Deluxe Ocean Room",
            1_200_000m, CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true,
            500_000m, null, null, Now, poiId: poi.Id, fulfilmentLocationLabel: "Bien Xanh Resort",
            pickupOrArrivalInstructions: "Nhận phòng tại quầy lễ tân, mang CCCD.",
            cancellationPolicySummary: "Miễn phí hủy trước 48 giờ.");
        service.SetPaymentPolicy(CommercialService.PaymentPolicyFull, null, Now);
        fixture.Database.CommercialServices.Add(service);
        await fixture.Database.SaveChangesAsync();
        return service;
    }
}