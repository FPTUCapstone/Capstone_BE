using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Bookings.Common;

public sealed record VerifiedBookingPayments(
    decimal VerifiedPaidAmount,
    PaymentTransaction? LatestPayment,
    bool HasAnySuccessfulPayment,
    bool IsAmountMatched);

/// <summary>
/// Defines the single payment-evidence rule used before a cancellation can promise or create a refund.
/// A denormalized booking payment status alone is not sufficient evidence for a refund.
/// Supports both single-installment (Full) and two-installment (Deposit + Balance) bookings.
/// </summary>
public static class BookingCancellationPaymentVerifier
{
    public static async Task<VerifiedBookingPayments> GetVerifiedPaymentsAsync(
        IApplicationDbContext dbContext,
        Booking booking,
        CancellationToken cancellationToken)
    {
        List<PaymentTransaction> successfulPayments = await dbContext.PaymentTransactions
            .Where(transaction => transaction.BookingId == booking.Id
                && transaction.TransactionType == PaymentTransaction.TypePayment
                && transaction.Status == PaymentTransactionStatus.Success)
            .OrderByDescending(transaction => transaction.CreatedAtUtc)
            .ThenByDescending(transaction => transaction.Id)
            .ToListAsync(cancellationToken);

        if (successfulPayments.Count == 0)
            return new VerifiedBookingPayments(0m, null, false, false);

        decimal expectedPaid = booking.Status == BookingStatus.DepositPaid
            ? booking.PaidAmount
            : booking.PaidAmount > 0m ? booking.PaidAmount : booking.TotalAmount;

        bool hasValidCaptureShape;
        decimal verifiedTotal;
        if (booking.PaymentPlan == BookingPaymentPlan.Deposit)
        {
            hasValidCaptureShape = successfulPayments.All(t =>
                    t.InstallmentType is PaymentInstallmentType.Deposit or PaymentInstallmentType.Balance)
                && successfulPayments.Select(t => t.InstallmentType).Distinct().Count() == successfulPayments.Count;
            verifiedTotal = successfulPayments.Sum(t => t.Amount);
        }
        else
        {
            // Full-payment bookings must have a single verified Full capture; multiple captures
            // indicate an ambiguous duplicate-capture state requiring manual reconciliation.
            hasValidCaptureShape = successfulPayments.Count == 1
                && successfulPayments[0].InstallmentType == PaymentInstallmentType.Full;
            verifiedTotal = successfulPayments[0].Amount;
        }

        bool isMatched = hasValidCaptureShape && expectedPaid > 0m && verifiedTotal == expectedPaid;
        return new VerifiedBookingPayments(verifiedTotal, successfulPayments[0], true, isMatched);
    }

    public static async Task<PaymentTransaction?> FindSuccessfulPaymentAsync(
        IApplicationDbContext dbContext,
        Booking booking,
        CancellationToken cancellationToken)
    {
        VerifiedBookingPayments verified = await GetVerifiedPaymentsAsync(dbContext, booking, cancellationToken);
        return verified.IsAmountMatched ? verified.LatestPayment : null;
    }

    /// <summary>UC-41 6.b1 (SRS 3.8.4.2): a successful payment exists but its verified amount does
    /// not match the booking's paid amount — <see cref="FindSuccessfulPaymentAsync"/> already
    /// filters by matching amount, so it alone cannot distinguish "no payment at all" (6.a1) from
    /// "payment exists but mismatched" (6.b1). Call this only after the amount-matched lookup
    /// above has already returned null, to tell the two cases apart.</summary>
    public static Task<PaymentTransaction?> FindAnySuccessfulPaymentAsync(
        IApplicationDbContext dbContext,
        Booking booking,
        CancellationToken cancellationToken) =>
        dbContext.PaymentTransactions
            .Where(transaction => transaction.BookingId == booking.Id
                && transaction.TransactionType == PaymentTransaction.TypePayment
                && transaction.Status == PaymentTransactionStatus.Success)
            .OrderByDescending(transaction => transaction.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
}