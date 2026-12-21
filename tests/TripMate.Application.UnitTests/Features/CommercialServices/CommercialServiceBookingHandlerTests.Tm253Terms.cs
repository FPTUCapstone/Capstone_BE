using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

/// <summary>
/// TM-253 service terms and deadlines (specs/TM-253-service-terms-and-deadlines-spec.md): the response deadline the
/// background job enforces, the minimum lead time of a request, and the terms frozen on the booking.
/// </summary>
public sealed partial class CommercialServiceBookingHandlerTests
{
    [Fact]
    public async Task Lifecycle_job_expires_a_same_day_request_half_an_hour_before_it_starts()
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        var start = Now.AddHours(2);
        fixture.Database.ServiceAvailability.Add(new ServiceAvailability(vehicle.Id, start, 2));
        await fixture.Database.SaveChangesAsync();
        var submitted = await Submit(fixture, vehicle.Id, start, start.AddDays(1));
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);

        (await RunLifecycleAsync(fixture, start.AddMinutes(-30).AddTicks(-1))).Should().Be(0);
        (await StatusOfAsync(fixture, submitted.Value.Id)).Should().Be(ServiceBooking.PendingConfirmation);

        (await RunLifecycleAsync(fixture, start.AddMinutes(-30))).Should().Be(1);
        (await StatusOfAsync(fixture, submitted.Value.Id)).Should().Be(ServiceBooking.Expired);
        (await fixture.Database.Notifications.AsNoTracking().CountAsync(item => item.UserId == TravelerId
            && item.RelatedEntityId == submitted.Value.Id)).Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData(59, false)]
    [InlineData(60, true)]
    public async Task A_request_must_start_at_least_an_hour_after_it_is_sent(int minutesAhead, bool accepted)
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        var start = Now.AddMinutes(minutesAhead);
        fixture.Database.ServiceAvailability.Add(new ServiceAvailability(vehicle.Id, start, 2));
        await fixture.Database.SaveChangesAsync();

        var submitted = await Submit(fixture, vehicle.Id, start, start.AddDays(1));

        submitted.IsSuccess.Should().Be(accepted, submitted.ErrorMessage);
        if (!accepted)
        {
            submitted.ErrorCode.Should().Be(CommercialServiceErrorCodes.TooSoon);
            (await fixture.Database.ServiceBookings.CountAsync()).Should().Be(0);
        }
    }

    [Fact]
    public async Task A_booking_keeps_the_terms_agreed_when_it_was_sent_after_the_provider_edits_the_service()
    {
        await using var fixture = await Fixture.Create();
        var service = await AddServiceWithTermsAsync(fixture);
        var bookingId = await ConfirmPaidAsync(fixture, service);

        var stored = await fixture.Database.CommercialServices.SingleAsync(item => item.Id == service.Id);
        stored.Update("Phòng tiêu chuẩn mới", 2_000_000m, CommercialService.PriceUnitPerNight,
            CommercialService.AvailabilityAvailable, true, 900_000m, null, null, Now.AddHours(2),
            poiId: stored.PoiId, fulfilmentLocationLabel: "Quầy mới ở tòa B",
            pickupOrArrivalInstructions: "Mang hộ chiếu bản gốc.", cancellationPolicySummary: "Không hoàn tiền.");
        await fixture.Database.SaveChangesAsync();
        fixture.Database.ChangeTracker.Clear();

        var view = await View(fixture, bookingId);

        view.ServiceName.Should().Be("Deluxe Ocean Room");
        view.FulfilmentLocationLabel.Should().Be("Bien Xanh Resort");
        view.PickupOrArrivalInstructions.Should().Be("Nhận phòng tại quầy lễ tân, mang CCCD.");
        view.CancellationPolicySummary.Should().Be("Miễn phí hủy trước 48 giờ.");
        view.RefundableDepositAmount.Should().Be(500_000m);
        view.LocationAddress.Should().Be("12 Võ Nguyên Giáp, Sơn Trà");
        view.LocationLatitude.Should().Be(16.05m);
        view.PriceUnit.Should().Be(CommercialService.PriceUnitPerNight);
        view.TermsSavedAtUtc.Should().Be(Now);
        view.CancellationRule.Should().Be(ServiceTerms.RuleTiered);
        view.ProviderContactPhone.Should().Be("0905123456", "the hotline is operational, not an agreed term");
    }

    [Fact]
    public async Task A_booking_made_before_terms_were_saved_reads_the_current_service()
    {
        await using var fixture = await Fixture.Create();
        var service = await AddServiceWithTermsAsync(fixture);
        var start = ServiceBooking.VietnamDateAt(DateTimeOffset.Parse("2026-12-10T08:00:00+07:00"), ServiceBooking.HotelCheckInTime);
        var legacy = ServiceBooking.CreatePendingRequest(TravelerId, service.Id, start, start.AddDays(2), 1, 2_400_000m, Now,
            serviceOption: service.Name, paymentPolicy: service.PaymentPolicy);
        legacy.SetSubmission(Guid.NewGuid(), new string('a', 64), "Traveler", "0905123456", "traveler@uat.test");
        legacy.PlanUse(service);
        fixture.Database.ServiceBookings.Add(legacy);
        await fixture.Database.SaveChangesAsync();
        fixture.Database.ChangeTracker.Clear();

        var view = await View(fixture, legacy.Id);

        view.TermsSavedAtUtc.Should().BeNull();
        view.CancellationRule.Should().BeNull();
        view.PickupOrArrivalInstructions.Should().Be("Nhận phòng tại quầy lễ tân, mang CCCD.");
        view.LocationAddress.Should().Be("12 Võ Nguyên Giáp, Sơn Trà");
    }

    [Fact]
    public async Task A_pay_at_venue_booking_is_free_to_cancel_before_it_starts()
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        var start = Now.AddDays(2);
        fixture.Database.ServiceAvailability.Add(new ServiceAvailability(vehicle.Id, start, 2));
        await fixture.Database.SaveChangesAsync();
        var submitted = await Submit(fixture, vehicle.Id, start, start.AddDays(1));
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);

        var view = await View(fixture, submitted.Value.Id);

        view.CancellationRule.Should().Be(ServiceTerms.RuleFreeBeforeStart);
        view.TermsSavedAtUtc.Should().Be(Now);
    }

    [Theory]
    [InlineData(1_000_000, CommercialService.PriceUnitPerNight, false)]
    [InlineData(1_200_000, CommercialService.PriceUnitPerItem, false)]
    [InlineData(1_200_000, CommercialService.PriceUnitPerNight, true)]
    public async Task A_request_sent_with_a_price_the_traveler_no_longer_sees_is_refused(int amount, string unit, bool accepted)
    {
        await using var fixture = await Fixture.Create();
        var service = await AddServiceWithTermsAsync(fixture);
        fixture.SetActor(TravelerId, nameof(UserRole.Traveler));
        fixture.Database.ChangeTracker.Clear();
        var body = new SubmitServiceBookingBody(service.Id, CheckIn, 1, "Traveler", "0905123456", "traveler@uat.test",
            EndsAt: CheckOut, ExpectedPriceAmount: amount, ExpectedPriceUnit: unit);

        var result = await fixture.BookingHandler().Handle(new SubmitCommercialServiceBooking(body, Guid.NewGuid()), default);

        result.IsSuccess.Should().Be(accepted, result.ErrorMessage);
        if (!accepted) result.ErrorCode.Should().Be(CommercialServiceErrorCodes.PriceChanged);
    }

    private static async Task<int> RunLifecycleAsync(Fixture fixture, DateTimeOffset at)
    {
        fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(at);
        fixture.Port.SetupGet(port => port.ServiceOffers).Returns(fixture.Database.ServiceOffers);
        fixture.Port.SetupGet(port => port.StayInquiries).Returns(fixture.Database.StayInquiries);
        fixture.Port.Setup(port => port.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task<bool>>>(),
                It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task<bool>> action, CancellationToken token) => action(token));
        fixture.Database.ChangeTracker.Clear();
        var processed = await new ServiceRequestLifecycleProcessor(fixture.Port.Object, fixture.Lock.Object,
            fixture.Clock.Object).ProcessAsync(default);
        fixture.Database.ChangeTracker.Clear();
        return processed;
    }

    private static Task<string> StatusOfAsync(Fixture fixture, long bookingId) =>
        fixture.Database.ServiceBookings.AsNoTracking().Where(item => item.Id == bookingId)
            .Select(item => item.Status).SingleAsync();
}