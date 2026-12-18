using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Stays;

/// <summary>TM-231 plan E1 (spec SB-12, SB-13, §12.5 E1–E5): offer lifecycle and the booking it becomes.</summary>
public sealed class ServiceOfferTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-09T03:00:00Z");
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-20T07:00:00Z");
    private static readonly DateTimeOffset End = DateTimeOffset.Parse("2026-12-22T05:00:00Z");

    [Fact]
    public void Create_opens_the_offer_for_24_hours()
    {
        var offer = NewOffer();

        offer.Status.Should().Be(ServiceOffer.Open);
        offer.ExpiresAtUtc.Should().Be(Now.AddHours(24));
        offer.CreatedAtUtc.Should().Be(Now);
        offer.Note.Should().Be("Giá ưu đãi");
        offer.ServiceBookingId.Should().BeNull();
    }

    [Theory]
    [InlineData(0, 1, 1_000_000)]
    [InlineData(1, 0, 1_000_000)]
    [InlineData(1, -1, 1_000_000)]
    [InlineData(1, 1, 0)]
    [InlineData(1, 1, -5)]
    [InlineData(1, 1, 500_000.5)]
    public void Create_rejects_invalid_ids_quantity_and_price(long inquiryId, int quantity, double price)
    {
        var create = () => ServiceOffer.Create(inquiryId, 20, 30, Start, End, quantity, (decimal)price, null, Now);

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Create_price_boundary_is_the_booking_maximum_as_an_integer()
    {
        var atMax = () => ServiceOffer.Create(1, 20, 30, Start, End, 1, 9_999_999_999m, null, Now);
        var over = () => ServiceOffer.Create(1, 20, 30, Start, End, 1, 10_000_000_000m, null, Now);

        atMax.Should().NotThrow();
        over.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Create_rejects_an_end_that_is_not_after_the_start_and_an_overlong_note()
    {
        var sameDay = () => ServiceOffer.Create(1, 20, 30, Start, Start, 1, 1_000_000m, null, Now);
        var longNote = () => ServiceOffer.Create(1, 20, 30, Start, End, 1, 1_000_000m,
            new string('n', ServiceOffer.NoteMaxLength + 1), Now);
        var maxNote = () => ServiceOffer.Create(1, 20, 30, Start, End, 1, 1_000_000m,
            new string('n', ServiceOffer.NoteMaxLength), Now);

        sameDay.Should().Throw<ArgumentException>();
        longNote.Should().Throw<ArgumentException>();
        maxNote.Should().NotThrow();
    }

    [Fact]
    public void A_blank_note_is_stored_as_null_and_a_note_is_trimmed()
    {
        ServiceOffer.Create(1, 20, 30, Start, End, 1, 1_000_000m, "   ", Now).Note.Should().BeNull();
        ServiceOffer.Create(1, 20, 30, Start, End, 1, 1_000_000m, "  ok  ", Now).Note.Should().Be("ok");
    }

    [Fact]
    public void Accept_works_until_the_exact_expiry_instant()
    {
        var justInTime = NewOffer();
        var atExpiry = NewOffer();

        justInTime.TryAccept(77, Now.AddHours(24).AddTicks(-1)).Should().BeTrue();
        atExpiry.TryAccept(77, Now.AddHours(24)).Should().BeFalse();

        justInTime.Status.Should().Be(ServiceOffer.Accepted);
        justInTime.ServiceBookingId.Should().Be(77);
        atExpiry.Status.Should().Be(ServiceOffer.Open, "expiry is a separate transition");
    }

    [Fact]
    public void Expire_happens_at_exactly_the_expiry_and_only_once()
    {
        var offer = NewOffer();

        offer.TryExpire(Now.AddHours(24).AddTicks(-1)).Should().BeFalse();
        offer.TryExpire(Now.AddHours(24)).Should().BeTrue();
        offer.TryExpire(Now.AddHours(25)).Should().BeFalse();

        offer.Status.Should().Be(ServiceOffer.Expired);
    }

    [Fact]
    public void Expire_now_closes_an_open_offer_that_can_no_longer_be_accepted()
    {
        var offer = NewOffer();

        offer.TryExpireNow().Should().BeTrue();
        offer.TryExpireNow().Should().BeFalse();

        offer.Status.Should().Be(ServiceOffer.Expired);
        offer.TryAccept(77, Now).Should().BeFalse();
    }

    [Fact]
    public void Withdraw_needs_an_open_unexpired_offer()
    {
        var open = NewOffer();
        var late = NewOffer();

        open.TryWithdraw(Now.AddHours(1)).Should().BeTrue();
        late.TryWithdraw(Now.AddHours(24)).Should().BeFalse();

        open.Status.Should().Be(ServiceOffer.Withdrawn);
        open.TryAccept(77, Now.AddHours(2)).Should().BeFalse();
        open.TryWithdraw(Now.AddHours(2)).Should().BeFalse();
    }

    [Theory]
    [InlineData(ServiceOffer.Accepted)]
    [InlineData(ServiceOffer.Expired)]
    [InlineData(ServiceOffer.Withdrawn)]
    public void A_closed_offer_cannot_be_accepted_withdrawn_or_expired_again(string status)
    {
        var offer = NewOffer();
        typeof(ServiceOffer).GetProperty(nameof(ServiceOffer.Status))!.SetValue(offer, status);

        offer.TryAccept(5, Now).Should().BeFalse();
        offer.TryWithdraw(Now).Should().BeFalse();
        offer.TryExpire(Now.AddDays(5)).Should().BeFalse();
        offer.TryExpireNow().Should().BeFalse();
    }

    [Fact]
    public void Accept_needs_a_persisted_booking()
    {
        var offer = NewOffer();

        offer.Invoking(item => item.TryAccept(0, Now)).Should().Throw<ArgumentOutOfRangeException>();
    }

    // ---- the booking an accepted offer becomes (SB-13, E3, E4) ----

    [Fact]
    public void Booking_from_an_offer_with_a_prepaid_policy_awaits_payment_for_24_hours_and_keeps_the_offer_price()
    {
        var offer = NewPersistedOffer(2_400_000m);

        var booking = ServiceBooking.CreateFromOffer(offer, 10, 55, "Deluxe", "Phòng yên tĩnh", "Nguyễn A", null,
            "a@example.test", CommercialService.PaymentPolicyDeposit, 30, Now);

        booking.Status.Should().Be(ServiceBooking.AwaitingPayment);
        booking.PaymentDeadlineUtc.Should().Be(Now.AddHours(24));
        booking.TotalPrice.Should().Be(2_400_000m);
        booking.AmountDueOnline.Should().Be(720_000m);
        booking.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyDeposit);
        booking.OfferId.Should().Be(900);
        booking.RespondedByUserId.Should().Be(30);
        booking.RespondedAtUtc.Should().Be(Now);
        booking.RequestSubmittedAtUtc.Should().Be(Now, "provider and traveler lists only show submitted requests");
        booking.StartAtUtc.Should().Be(Start);
        booking.EndAtUtc.Should().Be(End);
        booking.Quantity.Should().Be(2);
        booking.ItineraryId.Should().Be(55);
        booking.ServiceOption.Should().Be("Deluxe");
        booking.SpecialRequest.Should().Be("Phòng yên tĩnh");
        booking.SubmitKey.Should().BeNull();
    }

    [Fact]
    public void Booking_from_an_offer_with_pay_at_venue_is_confirmed_at_once()
    {
        var booking = ServiceBooking.CreateFromOffer(NewPersistedOffer(2_400_000m), 10, null, "Deluxe", null, "Nguyễn A",
            "0905123456", null, CommercialService.PaymentPolicyPayAtVenue, null, Now);

        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.PaymentDeadlineUtc.Should().BeNull();
        booking.AmountDueOnline.Should().Be(0);
        booking.RespondedByUserId.Should().Be(30);
    }

    [Fact]
    public void Booking_from_an_offer_maps_an_email_contact_and_a_phone_contact_separately()
    {
        var byEmail = ServiceBooking.CreateFromOffer(NewPersistedOffer(1_000_000m), 10, null, null, null, "A", null,
            "a@example.test", CommercialService.PaymentPolicyFull, null, Now);
        var byPhone = ServiceBooking.CreateFromOffer(NewPersistedOffer(1_000_000m), 10, null, null, null, "A",
            "0905123456", null, CommercialService.PaymentPolicyFull, null, Now);

        byEmail.ContactEmail.Should().Be("a@example.test");
        byEmail.ContactPhone.Should().BeNull();
        byPhone.ContactPhone.Should().Be("0905123456");
        byPhone.ContactEmail.Should().BeNull();
        byPhone.ContactName.Should().Be("A");
    }

    [Fact]
    public void Booking_from_an_offer_refuses_a_payment_window_shorter_than_30_minutes()
    {
        var soon = ServiceOffer.Create(1, 20, 30, Now.AddMinutes(29), Now.AddDays(2), 1, 1_000_000m, null, Now);
        typeof(ServiceOffer).GetProperty(nameof(ServiceOffer.Id))!.SetValue(soon, 901L);

        var create = () => ServiceBooking.CreateFromOffer(soon, 10, null, null, null, "A", null, "a@example.test",
            CommercialService.PaymentPolicyFull, null, Now);

        create.Should().Throw<InvalidOperationException>();
        ServiceBooking.PaymentWindowAvailable(Now.AddMinutes(30), Now).Should().BeTrue();
        ServiceBooking.PaymentWindowAvailable(Now.AddMinutes(29), Now).Should().BeFalse();
    }

    [Fact]
    public void A_prepaid_booking_from_an_offer_is_billed_on_the_offer_price_when_completed()
    {
        var booking = ServiceBooking.CreateFromOffer(NewPersistedOffer(2_400_000m), 10, null, null, null, "A", null,
            "a@example.test", CommercialService.PaymentPolicyFull, null, Now);
        booking.ApplyVerifiedPayment(2_400_000m, Now.AddHours(1), false, Now.AddHours(1))
            .Should().Be(ServicePaymentOutcome.Confirmed);

        booking.TryRecordOutcome(ServiceBooking.Completed, null, 30, booking.OutcomeAvailableAtUtc).Should().BeTrue();

        booking.ActualAmount.Should().Be(2_400_000m);
        booking.CommissionAmount.Should().Be(240_000m);
    }

    private static ServiceOffer NewOffer() =>
        ServiceOffer.Create(1, 20, 30, Start, End, 2, 2_400_000m, "  Giá ưu đãi ", Now);

    private static ServiceOffer NewPersistedOffer(decimal price)
    {
        var offer = ServiceOffer.Create(1, 20, 30, Start, End, 2, price, null, Now);
        typeof(ServiceOffer).GetProperty(nameof(ServiceOffer.Id))!.SetValue(offer, 900L);
        return offer;
    }
}