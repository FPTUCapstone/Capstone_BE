using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

/// <summary>TM-231 plan D1 (spec §12.4 D1–D4): cancellation tiers, provider cancellation and refund confirmation.</summary>
public sealed class ServiceBookingCancellationTests
{
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-12-09T01:00:00Z");
    private static readonly DateTimeOffset Accepted = Submitted.AddHours(1);
    private static readonly DateTimeOffset Start = Submitted.AddDays(10);

    [Theory]
    [InlineData(48 * 3600, 100)]
    [InlineData(48 * 3600 - 1, 50)]
    [InlineData(24 * 3600, 50)]
    [InlineData(24 * 3600 - 1, 0)]
    [InlineData(1, 0)]
    public void TravelerCancelOfAPaidBooking_RefundsByNoticeTier(int secondsBeforeStart, int percent)
    {
        var booking = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);
        var now = Start - TimeSpan.FromSeconds(secondsBeforeStart);

        booking.TryCancelByTraveler(now).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.CancelledBy.Should().Be(ServiceBooking.CancelledByTraveler);
        booking.CancelledAtUtc.Should().Be(now);
        booking.CommissionAmount.Should().Be(0);
        booking.RefundAmount.Should().Be(1_000_000m * percent / 100);
        booking.RefundStatus.Should().Be(percent == 0 ? ServiceBooking.RefundStatusNone : ServiceBooking.RefundStatusPending);
    }

    [Fact]
    public void TravelerCancel_AtOrAfterTheStart_IsRejected()
    {
        var atStart = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);
        var afterStart = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);

        atStart.TryCancelByTraveler(Start).Should().BeFalse();
        afterStart.TryCancelByTraveler(Start.AddMinutes(1)).Should().BeFalse();

        atStart.Status.Should().Be(ServiceBooking.Confirmed);
        atStart.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
    }

    [Fact]
    public void TravelerCancelOfADepositBooking_UsesTheAmountActuallyPaid_AndFloors()
    {
        // 333,333 x 30% = 99,999 paid; 50% of that is 49,999.5 -> 49,999.
        var booking = Confirmed(CommercialService.PaymentPolicyDeposit, 30, 333_333m);
        booking.AmountPaid.Should().Be(99_999m);

        booking.TryCancelByTraveler(Start.AddHours(-30)).Should().BeTrue();

        booking.RefundAmount.Should().Be(49_999m);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
    }

    [Fact]
    public void TravelerCancelOfAPayAtVenueBooking_NeverRefunds()
    {
        var booking = ServiceBooking.CreatePendingRequest(10, 20, Start, null, 1, 500_000m, Submitted);
        booking.TryAccept(30, Accepted).Should().BeTrue();
        booking.Status.Should().Be(ServiceBooking.Confirmed);

        booking.TryCancelByTraveler(Start.AddDays(-5)).Should().BeTrue();

        booking.RefundAmount.Should().Be(0);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
        booking.CancelledBy.Should().Be(ServiceBooking.CancelledByTraveler);
    }

    [Fact]
    public void TravelerCancelWhileAwaitingPayment_HasNothingToRefund()
    {
        var booking = AwaitingPayment(CommercialService.PaymentPolicyFull, null, 1_000_000m);

        booking.TryCancelByTraveler(Accepted.AddHours(1)).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.CancelledBy.Should().Be(ServiceBooking.CancelledByTraveler);
        booking.RefundAmount.Should().Be(0);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
    }

    [Fact]
    public void TravelerCancelWhilePendingConfirmation_KeepsTheExistingWindowRule()
    {
        var inWindow = ServiceBooking.CreatePendingRequest(10, 20, Start, null, 1, 500_000m, Submitted);
        var lateRequest = ServiceBooking.CreatePendingRequest(10, 20, Start, null, 1, 500_000m, Submitted);

        inWindow.TryCancelByTraveler(Submitted.AddHours(23)).Should().BeTrue();
        lateRequest.TryCancelByTraveler(Submitted.AddHours(24)).Should().BeFalse();

        inWindow.CancelledBy.Should().Be(ServiceBooking.CancelledByTraveler);
        inWindow.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
    }

    [Theory]
    [InlineData(ServiceBooking.Cancelled)]
    [InlineData(ServiceBooking.Completed)]
    [InlineData(ServiceBooking.NoShow)]
    [InlineData(ServiceBooking.PaymentExpired)]
    [InlineData(ServiceBooking.Rejected)]
    [InlineData(ServiceBooking.Expired)]
    public void TravelerCancel_IsRejectedInOtherStatuses(string status)
    {
        var booking = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);
        Set(booking, nameof(ServiceBooking.Status), status);

        booking.TryCancelByTraveler(Start.AddDays(-5)).Should().BeFalse();
        booking.Status.Should().Be(status);
    }

    [Fact]
    public void TravelerCancel_KeepsAPendingDuplicateRefund_AndRefundsOnlyTheBookingPayment()
    {
        // C11 left 1,000,000 to refund; the booking's own payment is the other 1,000,000.
        var booking = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);
        booking.ApplyVerifiedPayment(1_000_000m, Accepted.AddHours(3), false, Accepted.AddHours(3));
        booking.RefundAmount.Should().Be(1_000_000m);

        booking.TryCancelByTraveler(Start.AddHours(-30)).Should().BeTrue();

        booking.RefundAmount.Should().Be(1_500_000m);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
    }

    [Fact]
    public void ProviderCancelOfAPaidBooking_RefundsEverythingWhateverTheNotice()
    {
        var booking = Confirmed(CommercialService.PaymentPolicyDeposit, 30, 1_000_000m);

        booking.TryCancelByProvider("  Hết phòng do sự cố  ", Start.AddHours(-1)).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.CancelledBy.Should().Be(ServiceBooking.CancelledByProvider);
        booking.CancellationReason.Should().Be("Hết phòng do sự cố");
        booking.CancelledAtUtc.Should().Be(Start.AddHours(-1));
        booking.RefundAmount.Should().Be(300_000m);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        booking.CommissionAmount.Should().Be(0);
    }

    [Fact]
    public void ProviderCancelWhileAwaitingPayment_HasNothingToRefund()
    {
        var booking = AwaitingPayment(CommercialService.PaymentPolicyFull, null, 1_000_000m);

        booking.TryCancelByProvider("Không còn phòng", Accepted.AddHours(1)).Should().BeTrue();

        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
        booking.RefundAmount.Should().Be(0);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("a", true)]
    public void ProviderCancel_NeedsAReason(string? reason, bool allowed)
    {
        var booking = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);

        booking.TryCancelByProvider(reason, Start.AddDays(-3)).Should().Be(allowed);
    }

    [Fact]
    public void ProviderCancel_ReasonLengthBoundary()
    {
        var atLimit = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);
        var overLimit = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);

        atLimit.TryCancelByProvider(new string('x', ServiceBooking.CancellationReasonMaxLength), Start.AddDays(-3))
            .Should().BeTrue();
        overLimit.TryCancelByProvider(new string('x', ServiceBooking.CancellationReasonMaxLength + 1), Start.AddDays(-3))
            .Should().BeFalse();
        overLimit.Status.Should().Be(ServiceBooking.Confirmed);
    }

    [Theory]
    [InlineData(ServiceBooking.PendingConfirmation)]
    [InlineData(ServiceBooking.Cancelled)]
    [InlineData(ServiceBooking.Completed)]
    [InlineData(ServiceBooking.NoShow)]
    [InlineData(ServiceBooking.PaymentExpired)]
    public void ProviderCancel_IsRejectedInOtherStatuses(string status)
    {
        var booking = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);
        Set(booking, nameof(ServiceBooking.Status), status);

        booking.TryCancelByProvider("lý do", Start.AddDays(-3)).Should().BeFalse();
    }

    [Fact]
    public void RefundConfirmation_CompletesAPendingRefund_AndReplaysTheSameReference()
    {
        var booking = CancelledWithPendingRefund();

        booking.TryConfirmRefund("  FT2612090001 ", Start).Should().BeTrue();
        booking.RefundedAtUtc.Should().BeNull();
        booking.ReviewRefund("received", Start).Should().BeTrue();

        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusCompleted);
        booking.RefundReference.Should().Be("FT2612090001");
        booking.RefundedAtUtc.Should().Be(Start);
        booking.TryConfirmRefund("FT2612090001", Start.AddDays(1)).Should().BeTrue();
        booking.RefundedAtUtc.Should().Be(Start);
    }

    [Fact]
    public void RefundConfirmation_RejectsADifferentReferenceAfterCompletion()
    {
        var booking = CancelledWithPendingRefund();
        booking.TryConfirmRefund("FT-1", Start).Should().BeTrue();

        booking.TryConfirmRefund("FT-2", Start.AddHours(1)).Should().BeFalse();

        booking.RefundReference.Should().Be("FT-1");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void RefundConfirmation_NeedsAReference(string? reference) =>
        CancelledWithPendingRefund().TryConfirmRefund(reference, Start).Should().BeFalse();

    [Fact]
    public void RefundConfirmation_ReferenceLengthBoundary()
    {
        var atLimit = CancelledWithPendingRefund();
        var overLimit = CancelledWithPendingRefund();

        atLimit.TryConfirmRefund(new string('r', ServiceBooking.RefundReferenceMaxLength), Start).Should().BeTrue();
        overLimit.TryConfirmRefund(new string('r', ServiceBooking.RefundReferenceMaxLength + 1), Start).Should().BeFalse();
        overLimit.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
    }

    [Fact]
    public void RefundConfirmation_NeedsAPendingRefund()
    {
        var none = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);

        none.TryConfirmRefund("FT-1", Start).Should().BeFalse();
        none.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
    }

    [Fact]
    public void ACancellationThatReopensACompletedRefund_ClearsTheOldTransfer()
    {
        // The duplicate payment was already refunded (Completed); a later cancellation owes a new amount.
        var booking = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);
        booking.ApplyVerifiedPayment(1_000_000m, Accepted.AddHours(3), false, Accepted.AddHours(3));
        booking.TryConfirmRefund("FT-DUP", Accepted.AddHours(4)).Should().BeTrue();
        booking.ReviewRefund("received", Accepted.AddHours(4)).Should().BeTrue();

        booking.TryCancelByTraveler(Start.AddDays(-5)).Should().BeTrue();

        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        booking.RefundAmount.Should().Be(2_000_000m);
        booking.RefundReference.Should().BeNull();
        booking.RefundedAtUtc.Should().BeNull();
    }

    [Fact]
    public void Failed_transfer_is_rechecked_and_only_new_money_is_paid_again()
    {
        var b = CancelledWithPendingRefund();
        var first = b.RefundAmount;
        b.ReviewRefund("received", Start).Should().BeFalse();
        b.TryConfirmRefund("FT-A", Start).Should().BeTrue();
        b.ReviewRefund("verified", Start).Should().BeFalse();
        b.ReviewRefund("dispute", Start).Should().BeTrue();
        b.ReviewRefund("retry", Start).Should().BeTrue();
        b.TryConfirmRefund("FT-B", Start).Should().BeTrue();
        b.ApplyVerifiedPayment(100_000, Start, false, Start);
        b.ReviewRefund("received", Start).Should().BeTrue();
        b.RefundSettled.Should().Be(first);
        b.ReviewRefund("received", Start).Should().BeFalse();
        b.TryConfirmRefund("FT-C", Start).Should().BeTrue();
        b.RefundReported.Should().Be(100_000);
        b.ReviewRefund("dispute", Start).Should().BeTrue();
        b.ReviewRefund("verified", Start).Should().BeTrue();
        b.RefundSettled.Should().Be(first + 100_000);
        b.RefundStatus.Should().Be(ServiceBooking.RefundStatusCompleted);
    }

    private static ServiceBooking CancelledWithPendingRefund()
    {
        var booking = Confirmed(CommercialService.PaymentPolicyFull, null, 1_000_000m);
        booking.TryCancelByProvider("lý do", Start.AddDays(-3)).Should().BeTrue();
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        return booking;
    }

    private static ServiceBooking AwaitingPayment(string policy, int? percent, decimal total)
    {
        var booking = ServiceBooking.CreatePendingRequest(10, 20, Start, null, 1, total, Submitted,
            paymentPolicy: policy, depositPercent: percent);
        booking.TryAccept(30, Accepted).Should().BeTrue();
        return booking;
    }

    private static ServiceBooking Confirmed(string policy, int? percent, decimal total)
    {
        var booking = AwaitingPayment(policy, percent, total);
        booking.ApplyVerifiedPayment(booking.AmountDueOnline, Accepted.AddHours(2), false, Accepted.AddHours(2))
            .Should().Be(ServicePaymentOutcome.Confirmed);
        return booking;
    }

    private static void Set<T>(object instance, string property, T value) =>
        instance.GetType().GetProperty(property)!.SetValue(instance, value);
}