using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

/// <summary>
/// TM-253 service terms (D4): a provider answers before min(submitted + 24 h, start − 30 min), and a request that was
/// agreed up front (a stay offer or a provider's suggested time) is not bound by that deadline.
/// </summary>
public sealed class ServiceResponseDeadlineTests
{
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-12-22T08:00:00+07:00");

    private static ServiceBooking Request(DateTimeOffset start, string policy = CommercialService.PaymentPolicyPayAtVenue) =>
        ServiceBooking.CreatePendingRequest(10, 2, start, start.AddHours(2), 2, 600_000, Submitted,
            paymentPolicy: policy);

    [Fact]
    public void A_same_day_request_must_be_answered_half_an_hour_before_it_starts()
    {
        var lunch = DateTimeOffset.Parse("2026-12-22T12:00:00+07:00");
        var halfHourBefore = DateTimeOffset.Parse("2026-12-22T11:30:00+07:00");

        Request(lunch).ResponseDeadlineUtc.Should().Be(halfHourBefore);
        Request(lunch).TryDecide(ServiceBooking.Confirmed, null, 30, halfHourBefore.AddTicks(-1)).Should().BeTrue();
        Request(lunch).TryDecide(ServiceBooking.Confirmed, null, 30, halfHourBefore).Should().BeFalse();
        Request(lunch).TryDecide(ServiceBooking.Rejected, "Hết bàn", 30, halfHourBefore).Should().BeFalse();
    }

    [Fact]
    public void A_request_for_next_week_keeps_the_24_hour_window()
    {
        var booking = Request(DateTimeOffset.Parse("2026-12-29T19:00:00+07:00"));

        booking.ResponseDeadlineUtc.Should().Be(Submitted.AddHours(24));
    }

    [Fact]
    public void The_request_expires_and_stops_being_cancellable_at_the_new_deadline()
    {
        var lunch = DateTimeOffset.Parse("2026-12-22T12:00:00+07:00");
        var halfHourBefore = lunch.AddMinutes(-30);

        Request(lunch).TryExpire(halfHourBefore.AddTicks(-1)).Should().BeFalse();
        var expired = Request(lunch);
        expired.TryExpire(halfHourBefore).Should().BeTrue();
        expired.Status.Should().Be(ServiceBooking.Expired);
        Request(lunch).TryCancel(halfHourBefore).Should().BeFalse();
        Request(lunch).CanCancelByTraveler(halfHourBefore).Should().BeFalse();
    }

    [Fact]
    public void A_prepaid_request_accepted_at_the_deadline_still_has_the_minimum_time_to_pay()
    {
        var lunch = DateTimeOffset.Parse("2026-12-22T12:00:00+07:00");
        var booking = Request(lunch, CommercialService.PaymentPolicyFull);

        booking.TryAccept(30, lunch.AddMinutes(-30).AddTicks(-1)).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.AwaitingPayment);
        booking.PaymentDeadlineUtc.Should().Be(lunch);
    }

    [Fact]
    public void A_booking_agreed_up_front_is_not_bound_by_the_response_deadline()
    {
        var soon = Submitted.AddMinutes(20);
        var suggested = Request(soon);

        suggested.TryAccept(30, Submitted).Should().BeFalse("a traveler request must leave time to answer");
        suggested.TryAccept(30, Submitted, agreedUpFront: true).Should().BeTrue();
        suggested.Status.Should().Be(ServiceBooking.Confirmed);
    }

    [Fact]
    public void A_pay_at_venue_stay_offer_starting_within_half_an_hour_still_becomes_a_booking()
    {
        var offer = ServiceOffer.Create(1, 20, 30, Submitted.AddMinutes(20), Submitted.AddDays(1), 1, 900_000m, null,
            Submitted);
        typeof(ServiceOffer).GetProperty(nameof(ServiceOffer.Id))!.SetValue(offer, 901L);

        var booking = ServiceBooking.CreateFromOffer(offer, 10, null, "Deluxe", null, "Nguyễn A", "0905123456", null,
            CommercialService.PaymentPolicyPayAtVenue, null, Submitted);

        booking.Status.Should().Be(ServiceBooking.Confirmed);
    }
}