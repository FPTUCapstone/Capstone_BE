using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

/// <summary>TM-231 plan D2 (spec §12.4 D1–D2): the traveler cancels an accepted or confirmed booking.</summary>
public sealed partial class CommercialServiceBookingHandlerTests
{
    [Fact]
    public async Task Traveler_cancel_of_a_paid_booking_30_hours_before_start_reports_a_50_percent_refund_and_tells_the_provider()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var bookingId = await ConfirmPaidAsync(fixture, hotel);
        fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(HotelStart.AddHours(-30));

        var result = await Cancel(fixture, bookingId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(ServiceBooking.Cancelled);
        result.Value.RefundAmount.Should().Be(1_200_000m);
        result.Value.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        var stored = await fixture.Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == bookingId);
        stored.CancelledBy.Should().Be(ServiceBooking.CancelledByTraveler);
        var notice = await fixture.Database.Notifications.AsNoTracking().SingleAsync();
        notice.UserId.Should().Be(ProviderUserId);
        notice.Body.Should().Contain("1.200.000 VND");
        (await fixture.Database.AuditLogs.AsNoTracking().SingleAsync()).ActionType
            .Should().Be(ProviderRequestEvents.CancelActionType);
    }

    [Fact]
    public async Task Traveler_cancel_while_awaiting_payment_closes_the_open_payment_link()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var bookingId = await AcceptAsync(fixture, hotel);
        var channel = await fixture.Database.OperatorPaymentChannels.AsNoTracking().SingleAsync();
        var attempt = ServicePaymentAttempt.Create(bookingId, PaymentGateway.PayOS, 2_400_000, channel.Id, 1, "checksum-ref",
            Now, Now.AddMinutes(15));
        attempt.AttachLink("link-1", "https://pay.example.test/1", Now);
        fixture.Database.ServicePaymentAttempts.Add(attempt);
        await fixture.Database.SaveChangesAsync();

        var result = await Cancel(fixture, bookingId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.RefundAmount.Should().Be(0);
        result.Value.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
        (await fixture.Database.ServicePaymentAttempts.AsNoTracking().SingleAsync()).Status
            .Should().Be(ServicePaymentAttempt.Expired);
    }

    [Fact]
    public async Task Traveler_cancel_at_the_start_is_refused_and_changes_nothing()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var bookingId = await ConfirmPaidAsync(fixture, hotel);
        fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(HotelStart);

        var result = await Cancel(fixture, bookingId);

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
        (await fixture.Database.ServiceBookings.AsNoTracking().SingleAsync()).Status.Should().Be(ServiceBooking.Confirmed);
        fixture.Database.Notifications.Should().BeEmpty();
    }

    [Fact]
    public async Task Traveler_cancel_twice_returns_the_same_receipt_without_a_second_notice()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var bookingId = await ConfirmPaidAsync(fixture, hotel);
        fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(HotelStart.AddDays(-5));

        var first = await Cancel(fixture, bookingId);
        var second = await Cancel(fixture, bookingId);

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        second.Value.Should().Be(first.Value);
        fixture.Database.Notifications.Should().HaveCount(1);
        fixture.Database.AuditLogs.Should().HaveCount(1);
    }

    [Fact]
    public async Task Traveler_cannot_cancel_someone_elses_booking()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, channelReady: true);
        var bookingId = await ConfirmPaidAsync(fixture, hotel);
        fixture.AddUser(TravelerId + 1, UserRole.Traveler, AccountStatus.Active);
        await fixture.Database.SaveChangesAsync();
        fixture.SetActor(TravelerId + 1, nameof(UserRole.Traveler));
        fixture.Database.ChangeTracker.Clear();

        var result = await fixture.BookingHandler().Handle(new CancelTravelerServiceBooking(bookingId), default);

        result.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
    }

    // The stored hotel start is 14:00 (Vietnam) of the check-in date, not the 08:00 the traveler typed.
    private static DateTimeOffset HotelStart => ServiceBooking.VietnamDateAt(CheckIn, ServiceBooking.HotelCheckInTime);

    private async Task<long> AcceptAsync(Fixture fixture, CommercialService hotel)
    {
        var submitted = await Submit(fixture, hotel.Id, CheckIn, CheckOut);
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);
        var booking = await fixture.Database.ServiceBookings.SingleAsync(item => item.Id == submitted.Value.Id);
        booking.TryAccept(ProviderUserId, Now).Should().BeTrue();
        await fixture.Database.SaveChangesAsync();
        fixture.Database.ChangeTracker.Clear();
        return booking.Id;
    }

    private async Task<long> ConfirmPaidAsync(Fixture fixture, CommercialService hotel)
    {
        var bookingId = await AcceptAsync(fixture, hotel);
        var booking = await fixture.Database.ServiceBookings.SingleAsync(item => item.Id == bookingId);
        booking.ApplyVerifiedPayment(booking.AmountDueOnline, Now.AddHours(1), false, Now.AddHours(1))
            .Should().Be(ServicePaymentOutcome.Confirmed);
        await fixture.Database.SaveChangesAsync();
        fixture.Database.ChangeTracker.Clear();
        return bookingId;
    }

    private static async Task<TripMate.Application.Common.Models.Result<CommercialServiceSubmission>> Cancel(
        Fixture fixture, long bookingId)
    {
        fixture.SetActor(TravelerId, nameof(UserRole.Traveler));
        fixture.Database.ChangeTracker.Clear();
        return await fixture.BookingHandler().Handle(new CancelTravelerServiceBooking(bookingId), default);
    }
}