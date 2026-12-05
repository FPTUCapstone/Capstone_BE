using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Complaints;

internal static class ComplaintRefundBalance
{
    public static async Task<(decimal Paid, decimal Available)> ReadAsync(
        IApplicationDbContext dbContext, long bookingId, CancellationToken cancellationToken)
    {
        decimal paid = await dbContext.PaymentTransactions.AsNoTracking()
            .Where(item => item.BookingId == bookingId && item.TransactionType == PaymentTransaction.TypePayment &&
                item.Status == PaymentTransactionStatus.Success)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        decimal legacy = await dbContext.Refunds.AsNoTracking()
            .Where(item => item.BookingId == bookingId && item.Status != RefundStatus.Rejected)
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        // A disputed transfer can already have moved money. Keep it reserved as in Staff review.
        decimal direct = await dbContext.DirectRefundCases.AsNoTracking()
            .Where(item => item.BookingId == bookingId)
            .SumAsync(item => (decimal?)item.RefundAmountVnd, cancellationToken) ?? 0m;

        return (paid, Math.Max(0m, paid - legacy - direct));
    }
}