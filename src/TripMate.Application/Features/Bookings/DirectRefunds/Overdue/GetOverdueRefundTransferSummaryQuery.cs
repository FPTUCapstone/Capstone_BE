using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Bookings.DirectRefunds.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Bookings.DirectRefunds.Overdue;

/// <summary>TM-246: lets the Web dashboard warn a Tour Operator about overdue refund transfers.</summary>
public sealed record GetOverdueRefundTransferSummaryQuery : IRequest<Result<OverdueRefundTransferSummaryDto>>;

/// <param name="UnsettledCount">Overdue transfers not yet reported and confirmed.</param>
/// <param name="UnsettledAmountVnd">Their total refund amount.</param>
/// <param name="NewBookingsSuspended">BR-216: true while any overdue transfer is unsettled.</param>
/// <param name="CountedTowardLock">BR-217: overdue transfers currently counted toward the lock.</param>
/// <param name="LockThreshold">The count that locks the account.</param>
/// <param name="LockWindowDays">The period the count covers.</param>
/// <param name="NextTransferDeadlineAtUtc">Earliest deadline still ahead, if any.</param>
public sealed record OverdueRefundTransferSummaryDto(
    int UnsettledCount,
    long UnsettledAmountVnd,
    bool NewBookingsSuspended,
    int CountedTowardLock,
    int LockThreshold,
    int LockWindowDays,
    DateTimeOffset? NextTransferDeadlineAtUtc);

public sealed class GetOverdueRefundTransferSummaryQueryHandler(
    IApplicationDbContext dbContext, ICurrentUserService currentUser, IDateTimeProvider clock,
    OverdueTransferLockOptions options)
    : IRequestHandler<GetOverdueRefundTransferSummaryQuery, Result<OverdueRefundTransferSummaryDto>>
{
    public async Task<Result<OverdueRefundTransferSummaryDto>> Handle(
        GetOverdueRefundTransferSummaryQuery request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long operatorUserId || currentUser.Role != nameof(UserRole.TourOperator))
            return Result.Failure<OverdueRefundTransferSummaryDto>(
                DirectRefundErrorCodes.AccessDenied, "Tour Operator access is required.");

        DateTimeOffset nowUtc = clock.UtcNow;
        List<long> unsettledAmounts = await OverdueRefundTransfers.Unsettled(dbContext, nowUtc)
            .Where(transfer => transfer.OperatorUserId == operatorUserId)
            .Select(transfer => transfer.RefundAmountVnd)
            .ToListAsync(cancellationToken);
        int counted = await OverdueRefundTransferLockProcessor.CountAsync(
            dbContext, options, operatorUserId, nowUtc, cancellationToken);
        DateTimeOffset? nextDeadline = await (
            from refund in dbContext.DirectRefundCases.AsNoTracking()
            join booking in dbContext.Bookings.AsNoTracking() on refund.BookingId equals booking.Id
            where booking.TourSchedule.Tour.OperatorUserId == operatorUserId
                && refund.Status == DirectRefundCase.StatusAwaitingTransfer
                && refund.TransferDeadlineAtUtc >= nowUtc
            select refund.TransferDeadlineAtUtc).MinAsync(cancellationToken);

        return Result.Success(new OverdueRefundTransferSummaryDto(
            unsettledAmounts.Count, unsettledAmounts.Sum(), unsettledAmounts.Count > 0,
            counted, OverdueRefundTransfers.LockThreshold, OverdueRefundTransfers.LockWindowDays, nextDeadline));
    }
}