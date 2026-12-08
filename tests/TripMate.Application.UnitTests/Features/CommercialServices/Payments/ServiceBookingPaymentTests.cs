using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Payments;

/// <summary>TM-231 plan C4, domain part: how a verified payment changes a service booking (spec §12.3 C8–C11).</summary>
public sealed class ServiceBookingPaymentTests
{
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-12-09T01:00:00Z");
    private static readonly DateTimeOffset Accepted = Submitted.AddHours(1);
    private static readonly DateTimeOffset Start = Submitted.AddDays(5);
    private static readonly DateTimeOffset Deadline = Accepted.AddHours(24);

    [Theory]
    [InlineData(CommercialService.PaymentPolicyFull, null, 1_000_000, ServiceBooking.PaymentStatusPaid)]
    [InlineData(CommercialService.PaymentPolicyDeposit, 30, 300_000, ServiceBooking.PaymentStatusDepositPaid)]
    public void PaidWhileAwaitingPayment_ConfirmsTheBooking(string policy, int? percent, decimal due, string paymentStatus)
    {
        var booking = AwaitingPayment(policy, percent);
        booking.AmountDueOnline.Should().Be(due);

        var outcome = booking.ApplyVerifiedPayment(due, Deadline.AddMinutes(-1), capacityFree: false, Deadline.AddMinutes(-1));

        outcome.Should().Be(ServicePaymentOutcome.Confirmed);
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.PaymentStatus.Should().Be(paymentStatus);
        booking.AmountPaid.Should().Be(due);
        booking.PaidAtUtc.Should().Be(Deadline.AddMinutes(-1));
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
        booking.RefundAmount.Should().Be(0);
    }

    [Fact]
    public void PaidExactlyAtTheDeadline_StillCounts()
    {
        var booking = AwaitingPayment();

        booking.ApplyVerifiedPayment(booking.AmountDueOnline, Deadline, false, Deadline)
            .Should().Be(ServicePaymentOutcome.Confirmed);
    }

    [Fact]
    public void LatePaymentPaidInTime_WithCapacityFree_IsReinstated()
    {
        // C9: the expiry job ran, but the gateway says the money arrived before the deadline.
        var booking = Expired();

        var outcome = booking.ApplyVerifiedPayment(booking.AmountDueOnline, Deadline.AddSeconds(-5), capacityFree: true,
            Deadline.AddMinutes(10));

        outcome.Should().Be(ServicePaymentOutcome.Reinstated);
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusPaid);
        booking.PaidAtUtc.Should().Be(Deadline.AddSeconds(-5));
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
    }

    [Fact]
    public void LatePaymentPaidInTime_WithCapacityTaken_IsCancelledForRefund()
    {
        var booking = Expired();
        var due = booking.AmountDueOnline;

        var outcome = booking.ApplyVerifiedPayment(due, Deadline.AddSeconds(-5), capacityFree: false, Deadline.AddMinutes(10));

        outcome.Should().Be(ServicePaymentOutcome.RefundPending);
        AssertCancelledBySystemWithRefund(booking, due, Deadline.AddMinutes(10));
    }

    [Fact]
    public void PaymentAfterTheDeadline_IsCancelledForRefund_EvenWithCapacityFree()
    {
        var booking = Expired();
        var due = booking.AmountDueOnline;

        var outcome = booking.ApplyVerifiedPayment(due, Deadline.AddSeconds(1), capacityFree: true, Deadline.AddMinutes(10));

        outcome.Should().Be(ServicePaymentOutcome.RefundPending);
        AssertCancelledBySystemWithRefund(booking, due, Deadline.AddMinutes(10));
    }

    [Fact]
    public void PaymentAfterTheDeadline_BeforeTheExpiryJobRan_ExpiresThenRefunds()
    {
        var booking = AwaitingPayment();
        var due = booking.AmountDueOnline;

        var outcome = booking.ApplyVerifiedPayment(due, Deadline.AddMinutes(1), capacityFree: true, Deadline.AddMinutes(2));

        outcome.Should().Be(ServicePaymentOutcome.RefundPending);
        AssertCancelledBySystemWithRefund(booking, due, Deadline.AddMinutes(2));
    }

    [Fact]
    public void PaymentOnABookingCancelledByTheTraveler_KeepsWhoCancelled_AndRefundsInFull()
    {
        // C10. A traveler cancel of an AwaitingPayment booking arrives in slice D; the domain state is set directly here.
        var booking = AwaitingPayment();
        var due = booking.AmountDueOnline;
        SetCancelled(booking, ServiceBooking.CancelledByTraveler, Accepted.AddHours(2));

        var outcome = booking.ApplyVerifiedPayment(due, Accepted.AddHours(3), true, Accepted.AddHours(3));

        outcome.Should().Be(ServicePaymentOutcome.RefundPending);
        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.CancelledBy.Should().Be(ServiceBooking.CancelledByTraveler);
        booking.CancelledAtUtc.Should().Be(Accepted.AddHours(2));
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        booking.RefundAmount.Should().Be(due);
        booking.AmountPaid.Should().Be(due);
    }

    [Fact]
    public void ASecondPaymentForAPaidBooking_IsRecordedForRefund_WithoutOtherChanges()
    {
        // C11: two links raced; the booking keeps its first payment.
        var booking = AwaitingPayment();
        var due = booking.AmountDueOnline;
        booking.ApplyVerifiedPayment(due, Accepted.AddHours(2), false, Accepted.AddHours(2));

        var outcome = booking.ApplyVerifiedPayment(due, Accepted.AddHours(3), false, Accepted.AddHours(3));

        outcome.Should().Be(ServicePaymentOutcome.DuplicateRefund);
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusPaid);
        booking.PaidAtUtc.Should().Be(Accepted.AddHours(2));
        booking.AmountPaid.Should().Be(due * 2);
        booking.RefundAmount.Should().Be(due);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
    }

    [Fact]
    public void AThirdPayment_AddsToTheRefund()
    {
        var booking = AwaitingPayment();
        var due = booking.AmountDueOnline;
        booking.ApplyVerifiedPayment(due, Accepted.AddHours(2), false, Accepted.AddHours(2));
        booking.ApplyVerifiedPayment(due, Accepted.AddHours(3), false, Accepted.AddHours(3));

        booking.ApplyVerifiedPayment(due, Accepted.AddHours(4), false, Accepted.AddHours(4))
            .Should().Be(ServicePaymentOutcome.DuplicateRefund);

        booking.RefundAmount.Should().Be(due * 2);
    }

    [Fact]
    public void APrepaidBookingAutoCompleted_UsesItsFullPriceAsTheCommissionBase()
    {
        // Moved from slice B: D1 keeps 10% of the service price on the monthly statement, also for prepaid bookings.
        var booking = AwaitingPayment(CommercialService.PaymentPolicyDeposit, 30);
        booking.ApplyVerifiedPayment(booking.AmountDueOnline, Accepted.AddHours(2), false, Accepted.AddHours(2));

        booking.TryDefaultComplete(Start.AddDays(4)).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.ActualAmount.Should().Be(1_000_000m);
        booking.CommissionAmount.Should().Be(100_000m);
        booking.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusDepositPaid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ANonPositiveAmount_IsRejected(decimal amount) =>
        AwaitingPayment().Invoking(b => b.ApplyVerifiedPayment(amount, Accepted, true, Accepted))
            .Should().Throw<ArgumentOutOfRangeException>();

    private static void AssertCancelledBySystemWithRefund(ServiceBooking booking, decimal paid, DateTimeOffset now)
    {
        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.CancelledBy.Should().Be(ServiceBooking.CancelledBySystem);
        booking.CancelledAtUtc.Should().Be(now);
        booking.CommissionAmount.Should().Be(0);
        booking.AmountPaid.Should().Be(paid);
        booking.RefundAmount.Should().Be(paid);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        booking.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusUnpaid);
    }

    private static ServiceBooking AwaitingPayment(string policy = CommercialService.PaymentPolicyFull, int? percent = null)
    {
        var booking = ServiceBooking.CreatePendingRequest(10, 20, Start, null, 1, 1_000_000m, Submitted,
            paymentPolicy: policy, depositPercent: percent);
        booking.TryAccept(30, Accepted).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.AwaitingPayment);
        booking.PaymentDeadlineUtc.Should().Be(Deadline);
        return booking;
    }

    private static ServiceBooking Expired()
    {
        var booking = AwaitingPayment();
        booking.TryExpirePayment(Deadline).Should().BeTrue();
        return booking;
    }

    private static void SetCancelled(ServiceBooking booking, string by, DateTimeOffset at)
    {
        Set(booking, nameof(ServiceBooking.Status), ServiceBooking.Cancelled);
        Set(booking, nameof(ServiceBooking.CancelledBy), by);
        Set(booking, nameof(ServiceBooking.CancelledAtUtc), (DateTimeOffset?)at);
    }

    private static void Set<T>(object instance, string property, T value) =>
        instance.GetType().GetProperty(property)!.SetValue(instance, value);
}