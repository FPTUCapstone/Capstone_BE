using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Nearby;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

/// <summary>TM-231: what the traveler must see to pay or cancel a service booking without guessing the rules.</summary>
public sealed partial class CommercialServiceBookingHandlerTests
{
    [Fact]
    public async Task Crossing_a_refund_boundary_requires_a_fresh_quote()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var id = await ConfirmPaidAsync(fixture, hotel);
        fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(HotelStart.AddHours(-48));
        var quote = (await View(fixture, id)).CancelRefundAmount;
        fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(HotelStart.AddHours(-47));
        var result = await fixture.BookingHandler().Handle(new CancelTravelerServiceBooking(id, quote), default);
        result.IsSuccess.Should().BeFalse();
        (await View(fixture, id)).CanCancel.Should().BeTrue();
    }

    [Theory]
    [InlineData(-48, 2_400_000)]
    [InlineData(-47, 1_200_000)]
    [InlineData(-24, 1_200_000)]
    [InlineData(-23, 0)]
    public async Task Traveler_view_quotes_the_refund_that_cancelling_now_would_give(int hoursFromStart, int expected)
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var bookingId = await ConfirmPaidAsync(fixture, hotel);
        fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(HotelStart.AddHours(hoursFromStart));

        var view = await View(fixture, bookingId);
        var receipt = await Cancel(fixture, bookingId);

        view.CanCancel.Should().BeTrue();
        view.CancelRefundAmount.Should().Be(expected);
        receipt.Value.RefundAmount.Should().Be(view.CancelRefundAmount);
    }

    [Fact]
    public async Task Traveler_view_allows_cancelling_while_waiting_for_payment_and_refuses_it_from_the_start()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var bookingId = await AcceptAsync(fixture, hotel);

        var waiting = await View(fixture, bookingId);
        fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(HotelStart);
        var started = await View(fixture, bookingId);

        waiting.CanCancel.Should().BeTrue();
        waiting.CancelRefundAmount.Should().Be(0);
        started.CanCancel.Should().BeFalse();
        started.CancelRefundAmount.Should().Be(0);
    }

    [Fact]
    public async Task Traveler_view_shows_who_cancelled_why_and_the_refund_reference()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var bookingId = await ConfirmPaidAsync(fixture, hotel);
        var booking = await fixture.Database.ServiceBookings.SingleAsync(item => item.Id == bookingId);
        booking.TryCancelByProvider("Phòng đang sửa chữa", Now.AddHours(2)).Should().BeTrue();
        booking.TryConfirmRefund("FT123", Now.AddHours(3)).Should().BeTrue();
        booking.ReviewRefund("received", Now.AddHours(4)).Should().BeTrue();
        await fixture.Database.SaveChangesAsync();

        var view = await View(fixture, bookingId);

        view.CanCancel.Should().BeFalse();
        view.CancelledBy.Should().Be(ServiceBooking.CancelledByProvider);
        view.CancellationReason.Should().Be("Phòng đang sửa chữa");
        view.RefundReference.Should().Be("FT123");
    }

    [Fact]
    public async Task Slots_show_units_held_by_awaiting_payment_and_by_every_day_of_a_multi_day_rental()
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        var day = Now.AddDays(3);
        for (var offset = 0; offset < 3; offset++)
            fixture.Database.ServiceAvailability.Add(new ServiceAvailability(vehicle.Id, day.AddDays(offset), 5));
        var confirmed = ServiceBooking.CreatePendingRequest(TravelerId, vehicle.Id, day, day.AddDays(2), 2, 800_000m, Now);
        confirmed.TryAccept(ProviderUserId, Now).Should().BeTrue();
        var awaiting = ServiceBooking.CreatePendingRequest(TravelerId, vehicle.Id, day.AddDays(1), day.AddDays(2), 1,
            200_000m, Now, paymentPolicy: CommercialService.PaymentPolicyFull);
        awaiting.TryAccept(ProviderUserId, Now).Should().BeTrue();
        var pending = ServiceBooking.CreatePendingRequest(TravelerId, vehicle.Id, day.AddDays(2), day.AddDays(3), 4, 800_000m, Now);
        fixture.Database.ServiceBookings.AddRange(confirmed, awaiting, pending);
        await fixture.Database.SaveChangesAsync();

        var slots = await fixture.BookingHandler().Handle(
            new ListCommercialServiceSlots(vehicle.Id, ForProvider: false, Now, Now.AddDays(10)), default);

        slots.IsSuccess.Should().BeTrue(slots.ErrorMessage);
        slots.Value.Select(slot => slot.RemainingQuantity).Should().Equal(3, 2, 5);
    }

    [Theory]
    [InlineData(CommercialService.PaymentPolicyPayAtVenue, false, NearbyCommercialServiceDto.BookingModeRequest)]
    [InlineData(CommercialService.PaymentPolicyFull, true, NearbyCommercialServiceDto.BookingModeRequest)]
    [InlineData(CommercialService.PaymentPolicyFull, false, NearbyCommercialServiceDto.BookingModeContactOnly)]
    public async Task Options_tell_how_the_service_is_paid_and_whether_it_takes_requests(string policy, bool ready, string mode)
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        vehicle.SetPaymentPolicy(policy, null, Now);
        if (ready) fixture.Database.OperatorPaymentChannels.Add(ReadyChannel());
        await fixture.Database.SaveChangesAsync();

        var options = await fixture.BookingHandler().Handle(new ListBookableServiceOptions(false), default);

        var option = options.Value.Should().ContainSingle().Which;
        option.PaymentPolicy.Should().Be(policy);
        option.BookingMode.Should().Be(mode);
    }

    private static async Task<TravelerServiceBooking> View(Fixture fixture, long bookingId)
    {
        fixture.SetActor(TravelerId, nameof(UserRole.Traveler));
        var result = await fixture.BookingHandler().Handle(new GetTravelerServiceBooking(bookingId), default);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        return result.Value;
    }
}