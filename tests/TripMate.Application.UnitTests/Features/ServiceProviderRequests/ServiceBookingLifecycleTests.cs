using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

public sealed class ServiceBookingLifecycleTests
{
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-11-10T04:00:00Z");

    [Theory]
    [InlineData("2026-11-12T23:00:00+07:00", "2026-11-13T01:00:00+07:00", "2026-11-14T00:00:00+07:00")]
    [InlineData("2026-11-12T14:00:00+07:00", "2026-11-18T12:00:00+07:00", "2026-11-19T00:00:00+07:00")]
    public void Legacy_manual_completion_waits_for_the_first_midnight_after_return(string start, string end, string opens)
    {
        var booking = ServiceBooking.CreatePendingRequest(10, 2, DateTimeOffset.Parse(start), DateTimeOffset.Parse(end),
            1, 600_000, Submitted);
        booking.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted).Should().BeTrue();
        var boundary = DateTimeOffset.Parse(opens);
        booking.TryRecordOutcome(ServiceBooking.Completed, 600_000, 30, boundary.AddTicks(-1)).Should().BeFalse();
        booking.CommissionAmount.Should().Be(0);
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.TryRecordOutcome(ServiceBooking.Completed, 600_000, 30, boundary).Should().BeTrue();
        booking.IsAutoCompleted.Should().BeFalse();
    }

    [Fact]
    public void Rejection_requires_reason_and_decision_is_final()
    {
        var booking = Request();
        booking.TryDecide(ServiceBooking.Rejected, " ", 30, Submitted).Should().BeFalse();
        booking.TryDecide(ServiceBooking.Rejected, " Fully booked ", 30, Submitted).Should().BeTrue();
        booking.RejectionReason.Should().Be("Fully booked");
        booking.RespondedByUserId.Should().Be(30);
        booking.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted).Should().BeFalse();
        booking.CommissionAmount.Should().Be(0);
    }

    [Fact]
    public void Outcome_opens_at_next_Vietnam_midnight_and_floors_commission()
    {
        var booking = Request();
        booking.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted).Should().BeTrue();
        booking.TryRecordOutcome(ServiceBooking.Completed, 123456.78m, 30,
            DateTimeOffset.Parse("2026-11-12T16:59:59Z")).Should().BeFalse();
        booking.TryRecordOutcome(ServiceBooking.Completed, 123456.78m, 30,
            DateTimeOffset.Parse("2026-11-12T17:00:00Z")).Should().BeTrue();
        booking.CommissionAmount.Should().Be(12345m);
        booking.TotalPrice.Should().Be(234567.89m);
        booking.TryRecordOutcome(ServiceBooking.NoShow, null, 30,
            DateTimeOffset.Parse("2026-11-13T17:00:00Z")).Should().BeFalse();
    }

    [Fact]
    public void Automatic_completion_uses_three_complete_Vietnam_days_after_requested_date()
    {
        var booking = Request();
        booking.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted).Should().BeTrue();
        // Requested date is November 12. November 13, 14 and 15 are the three response days.
        booking.TryDefaultComplete(DateTimeOffset.Parse("2026-11-15T16:59:59Z")).Should().BeFalse();
        booking.TryDefaultComplete(DateTimeOffset.Parse("2026-11-15T17:00:00Z")).Should().BeTrue();
        booking.ActualAmount.Should().Be(234567.89m);
        booking.CommissionAmount.Should().Be(23456m);
        booking.IsAutoCompleted.Should().BeTrue();
    }

    [Theory]
    [InlineData(ServiceBooking.Completed, 100000)]
    [InlineData(ServiceBooking.NoShow, 0)]
    public void Manual_outcomes_close_when_automatic_completion_becomes_due(string outcome, decimal amount)
    {
        var booking = Request();
        booking.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted).Should().BeTrue();
        booking.TryRecordOutcome(outcome, amount, 30, booking.AutoCompleteAtUtc).Should().BeFalse();
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.TryDefaultComplete(booking.AutoCompleteAtUtc).Should().BeTrue();
        booking.IsAutoCompleted.Should().BeTrue();
        booking.ActualAmount.Should().Be(booking.TotalPrice);
    }

    [Fact]
    public void Legacy_confirmed_booking_is_never_processed_by_lifecycle()
    {
        var booking = new ServiceBooking();
        typeof(ServiceBooking).GetProperty(nameof(ServiceBooking.Status))!.SetValue(booking, "Confirmed");
        booking.TryDefaultComplete(Submitted.AddYears(1)).Should().BeFalse();
        booking.TryRecordOutcome(ServiceBooking.NoShow, null, 30, Submitted.AddYears(1)).Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10000000000)]
    public void Manual_completion_requires_positive_amount_within_database_precision(decimal amount)
    {
        var booking = Request();
        booking.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted);
        booking.TryRecordOutcome(ServiceBooking.Completed, amount, 30, Submitted.AddDays(3)).Should().BeFalse();
    }

    [Fact]
    public void No_show_carries_zero_commission()
    {
        var booking = Request();
        booking.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted);
        booking.TryRecordOutcome(ServiceBooking.NoShow, null, 30, Submitted.AddDays(3)).Should().BeTrue();
        booking.CommissionAmount.Should().Be(0);
        booking.ActualAmount.Should().Be(0);
    }

    private static ServiceBooking Request() => ServiceBooking.CreatePendingRequest(10, 20,
        DateTimeOffset.Parse("2026-11-12T15:00:00Z"), null, 2, 234567.89m, Submitted);

    [Fact]
    public void Decision_at_exact_response_deadline_is_refused_and_request_can_expire()
    {
        var booking = ServiceBooking.CreatePendingRequest(10, 20,
            DateTimeOffset.Parse("2026-11-12T15:00:00Z"), null, 2, 123456.78m, Submitted);

        booking.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted.AddHours(24)).Should().BeFalse();
        booking.TryExpire(Submitted.AddHours(24)).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Expired);
        booking.CommissionAmount.Should().Be(0);
        booking.TryExpire(Submitted.AddHours(25)).Should().BeFalse();
    }

    // ---- TM-231 slice B (spec §4, §12.2 B3, B4, B8) ----

    private static readonly DateTimeOffset FarStart = Submitted.AddDays(5);

    private static ServiceBooking Prepaid(string policy, int? percent, decimal total, DateTimeOffset? start = null) =>
        ServiceBooking.CreatePendingRequest(10, 20, start ?? FarStart, null, 1, total, Submitted,
            paymentPolicy: policy, depositPercent: percent);

    [Fact]
    public void Legacy_factory_call_snapshots_pay_at_venue_with_nothing_due_online()
    {
        var booking = Request();

        booking.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyPayAtVenue);
        booking.DepositPercent.Should().BeNull();
        booking.AmountDueOnline.Should().Be(0);
        booking.AmountPaid.Should().Be(0);
        booking.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusUnpaid);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
        booking.PaymentDeadlineUtc.Should().BeNull();
    }

    [Theory]
    [InlineData(CommercialService.PaymentPolicyFull, null, 500000, 500000)]
    [InlineData(CommercialService.PaymentPolicyDeposit, 30, 333333, 99999)]
    [InlineData(CommercialService.PaymentPolicyDeposit, 10, 20000, 2000)]
    [InlineData(CommercialService.PaymentPolicyPayAtVenue, null, 500000, 0)]
    public void Request_snapshots_policy_and_floors_the_amount_due_online(
        string policy, int? percent, decimal total, decimal expectedDue)
    {
        var booking = Prepaid(policy, percent, total);

        booking.PaymentPolicy.Should().Be(policy);
        booking.DepositPercent.Should().Be(percent);
        booking.AmountDueOnline.Should().Be(expectedDue);
        ServiceBooking.AmountDueOnlineFor(policy, percent, total).Should().Be(expectedDue);
    }

    [Theory]
    [InlineData(CommercialService.PaymentPolicyFull, null, 1999)]
    [InlineData(CommercialService.PaymentPolicyDeposit, 10, 19990)]
    [InlineData(CommercialService.PaymentPolicyDeposit, null, 500000)]
    [InlineData(CommercialService.PaymentPolicyDeposit, 9, 500000)]
    [InlineData(CommercialService.PaymentPolicyFull, 50, 500000)]
    [InlineData("Later", null, 500000)]
    public void Request_rejects_invalid_policy_snapshot_or_online_amount_below_the_gateway_minimum(
        string policy, int? percent, decimal total)
    {
        var create = () => Prepaid(policy, percent, total);

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Accept_pay_at_venue_confirms_directly()
    {
        var booking = Request();

        booking.TryAccept(30, Submitted).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.PaymentDeadlineUtc.Should().BeNull();
        booking.RespondedByUserId.Should().Be(30);
    }

    [Fact]
    public void Accept_prepaid_waits_for_payment_for_24_hours_when_the_start_is_far()
    {
        var booking = Prepaid(CommercialService.PaymentPolicyFull, null, 500000);

        booking.TryAccept(30, Submitted).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.AwaitingPayment);
        booking.PaymentDeadlineUtc.Should().Be(Submitted.AddHours(24));
        booking.RespondedAtUtc.Should().Be(Submitted);
        booking.CommissionAmount.Should().Be(0);
    }

    [Fact]
    public void Accept_prepaid_deadline_is_the_start_when_the_start_is_sooner_than_24_hours()
    {
        var booking = Prepaid(CommercialService.PaymentPolicyDeposit, 50, 500000, Submitted.AddHours(5));

        booking.TryAccept(30, Submitted).Should().BeTrue();

        booking.PaymentDeadlineUtc.Should().Be(Submitted.AddHours(5));
    }

    [Fact]
    public void Accept_prepaid_needs_a_payment_window_of_at_least_30_minutes()
    {
        var start = Submitted.AddHours(3);
        var tooLate = Prepaid(CommercialService.PaymentPolicyFull, null, 500000, start);
        var justInTime = Prepaid(CommercialService.PaymentPolicyFull, null, 500000, start);
        var tooLateAt = start - ServiceBooking.MinimumPaymentWindow + TimeSpan.FromSeconds(1);
        // TM-253 (D4): the response deadline is start − 30 min, exclusive, so the last accept leaves just over 30 min.
        var justInTimeAt = start - ServiceBooking.MinimumPaymentWindow - TimeSpan.FromSeconds(1);

        tooLate.HasPaymentWindow(tooLateAt).Should().BeFalse();
        tooLate.TryAccept(30, tooLateAt).Should().BeFalse();
        tooLate.Status.Should().Be(ServiceBooking.PendingConfirmation);
        justInTime.HasPaymentWindow(start - ServiceBooking.MinimumPaymentWindow).Should().BeTrue();
        justInTime.TryAccept(30, start - ServiceBooking.MinimumPaymentWindow).Should().BeFalse("the response deadline has passed");
        justInTime.TryAccept(30, justInTimeAt).Should().BeTrue();
        justInTime.PaymentDeadlineUtc.Should().Be(start);
    }

    [Fact]
    public void Prepaid_booking_cannot_be_confirmed_without_payment_but_can_be_rejected()
    {
        var confirm = Prepaid(CommercialService.PaymentPolicyFull, null, 500000);
        var reject = Prepaid(CommercialService.PaymentPolicyFull, null, 500000);

        confirm.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted).Should().BeFalse();
        confirm.Status.Should().Be(ServiceBooking.PendingConfirmation);
        reject.TryDecide(ServiceBooking.Rejected, "Fully booked", 30, Submitted).Should().BeTrue();
    }

    [Fact]
    public void Accept_is_refused_outside_pending_confirmation_and_after_the_response_deadline()
    {
        var late = Prepaid(CommercialService.PaymentPolicyFull, null, 500000);
        late.TryAccept(30, Submitted.AddHours(24)).Should().BeFalse();

        var twice = Prepaid(CommercialService.PaymentPolicyFull, null, 500000);
        twice.TryAccept(30, Submitted).Should().BeTrue();
        twice.TryAccept(30, Submitted).Should().BeFalse();
        twice.TryAccept(0, Submitted).Should().BeFalse();
    }

    [Fact]
    public void Awaiting_payment_expires_only_at_its_deadline()
    {
        var booking = Prepaid(CommercialService.PaymentPolicyFull, null, 500000);
        booking.TryAccept(30, Submitted).Should().BeTrue();

        booking.TryExpirePayment(Submitted.AddHours(24).AddTicks(-1)).Should().BeFalse();
        booking.TryExpirePayment(Submitted.AddHours(24)).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.PaymentExpired);
        booking.CommissionAmount.Should().Be(0);
        booking.TryExpirePayment(Submitted.AddHours(25)).Should().BeFalse();
        Request().TryExpirePayment(Submitted.AddYears(1)).Should().BeFalse();
    }

    [Fact]
    public void Awaiting_payment_is_not_a_confirmed_booking_for_outcome_or_auto_completion()
    {
        var booking = Prepaid(CommercialService.PaymentPolicyFull, null, 500000);
        booking.TryAccept(30, Submitted).Should().BeTrue();

        booking.TryRecordOutcome(ServiceBooking.NoShow, null, 30, booking.OutcomeAvailableAtUtc).Should().BeFalse();
        booking.TryDefaultComplete(booking.AutoCompleteAtUtc).Should().BeFalse();
        booking.TryExpire(Submitted.AddDays(2)).Should().BeFalse();
    }

    // ---- TM-231 SB-11 / P7: a prepaid booking is billed on its full price ----

    private static ServiceBooking PaidConfirmed(string policy, int? percent, decimal total)
    {
        var booking = Prepaid(policy, percent, total);
        booking.TryAccept(30, Submitted).Should().BeTrue();
        booking.ApplyVerifiedPayment(booking.AmountDueOnline, Submitted.AddHours(1), false, Submitted.AddHours(1))
            .Should().Be(ServicePaymentOutcome.Confirmed);
        return booking;
    }

    [Theory]
    [InlineData(CommercialService.PaymentPolicyFull, null, 1_000_000)]
    [InlineData(CommercialService.PaymentPolicyDeposit, 30, 1_000_000)]
    public void Prepaid_completed_outcome_without_an_amount_uses_the_total_price_as_the_commission_base(
        string policy, int? percent, decimal total)
    {
        var booking = PaidConfirmed(policy, percent, total);

        booking.TryRecordOutcome(ServiceBooking.Completed, null, 30, booking.OutcomeAvailableAtUtc).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.ActualAmount.Should().Be(total);
        booking.CommissionAmount.Should().Be(100_000m);
    }

    [Fact]
    public void Prepaid_completed_outcome_accepts_the_total_price_but_no_other_amount()
    {
        var same = PaidConfirmed(CommercialService.PaymentPolicyFull, null, 1_000_000);
        var different = PaidConfirmed(CommercialService.PaymentPolicyFull, null, 1_000_000);

        same.TryRecordOutcome(ServiceBooking.Completed, 1_000_000m, 30, same.OutcomeAvailableAtUtc).Should().BeTrue();
        different.TryRecordOutcome(ServiceBooking.Completed, 900_000m, 30, different.OutcomeAvailableAtUtc).Should().BeFalse();

        different.Status.Should().Be(ServiceBooking.Confirmed);
    }

    [Fact]
    public void Pay_at_venue_completed_outcome_still_needs_the_actual_amount()
    {
        var booking = Request();
        booking.TryDecide(ServiceBooking.Confirmed, null, 30, Submitted).Should().BeTrue();

        booking.TryRecordOutcome(ServiceBooking.Completed, null, 30, booking.OutcomeAvailableAtUtc).Should().BeFalse();
    }
}