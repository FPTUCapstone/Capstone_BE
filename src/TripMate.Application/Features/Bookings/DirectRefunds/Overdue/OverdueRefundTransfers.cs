using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Bookings.DirectRefunds.Overdue;

/// <summary>A refund transfer the Tour Operator did not report within 72 hours (BR-217).</summary>
public sealed class OverdueRefundTransfer
{
    public long OperatorUserId { get; init; }
    public string Status { get; init; } = string.Empty;
    public DateTimeOffset DeadlineAtUtc { get; init; }
    public long RefundAmountVnd { get; init; }
}

/// <summary>The one definition of "overdue refund transfer" shared by the booking suspension
/// (BR-216), the automatic lock and its unlock (BR-217), and the operator's own summary.</summary>
public static class OverdueRefundTransfers
{
    public const int LockThreshold = 3;
    public const int LockWindowDays = 90;

    /// <summary>Recorded on the account; also how an overdue-transfer lock is recognised later.</summary>
    public const string LockReason = "Overdue refund transfers (BR-217)";

    /// <summary>Overdue transfers, settled or not. A deadline that passed counts at once, without
    /// waiting for the hourly sweep to set the flag.</summary>
    public static IQueryable<OverdueRefundTransfer> All(IApplicationDbContext db, DateTimeOffset nowUtc) =>
        from refund in db.DirectRefundCases.AsNoTracking()
        join booking in db.Bookings.AsNoTracking() on refund.BookingId equals booking.Id
        where refund.TransferDeadlineAtUtc != null
            && (refund.IsOverdueFlag
                || (refund.Status == DirectRefundCase.StatusAwaitingTransfer && refund.TransferDeadlineAtUtc < nowUtc))
        select new OverdueRefundTransfer
        {
            OperatorUserId = booking.TourSchedule.Tour.OperatorUserId,
            Status = refund.Status,
            DeadlineAtUtc = refund.TransferDeadlineAtUtc!.Value,
            RefundAmountVnd = refund.RefundAmountVnd,
        };

    /// <summary>Overdue transfers not yet both reported and confirmed (BR-216).</summary>
    public static IQueryable<OverdueRefundTransfer> Unsettled(IApplicationDbContext db, DateTimeOffset nowUtc) =>
        All(db, nowUtc).Where(transfer => transfer.Status != DirectRefundCase.StatusCompleted);

    public static Task<bool> HasUnsettledAsync(
        IApplicationDbContext db, long operatorUserId, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Unsettled(db, nowUtc).AnyAsync(transfer => transfer.OperatorUserId == operatorUserId, cancellationToken);

    public static bool IsLockedByOverdueTransfers(User user) =>
        user is { Role: UserRole.TourOperator, Status: AccountStatus.Locked, LockReason: LockReason };
}