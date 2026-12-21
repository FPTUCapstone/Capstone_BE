using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Revenue.Common;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Dashboard;

public sealed class GetOperatorDashboardMetricsQueryHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    OperatorRevenueAggregator revenue)
    : IRequestHandler<GetOperatorDashboardMetricsQuery, Result<OperatorDashboardMetricsResponse>>
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private const string RevenueGranularity = "monthly";

    public async Task<Result<OperatorDashboardMetricsResponse>> Handle(
        GetOperatorDashboardMetricsQuery request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long operatorId || currentUser.Role != nameof(UserRole.TourOperator))
            return Denied();

        var eligible = await db.OperatorProfiles.AsNoTracking().AnyAsync(profile =>
            profile.UserId == operatorId &&
            profile.ApprovalStatus == OperatorApprovalStatus.Approved &&
            profile.User.Role == UserRole.TourOperator &&
            profile.User.Status == AccountStatus.Active, cancellationToken);
        if (!eligible) return Denied();

        // One clock snapshot defines both the current metrics and the Vietnam calendar month.
        var now = clock.UtcNow.ToUniversalTime();
        var local = now.ToOffset(VietnamOffset);
        var monthStart = new DateOnly(local.Year, local.Month, 1);
        var monthEndExclusive = monthStart.AddMonths(1);
        var from = new DateTimeOffset(monthStart.ToDateTime(TimeOnly.MinValue), VietnamOffset).ToUniversalTime();
        var until = new DateTimeOffset(monthEndExclusive.ToDateTime(TimeOnly.MinValue), VietnamOffset).ToUniversalTime();

        var activeTours = await db.Tours.AsNoTracking().CountAsync(tour =>
            tour.OperatorUserId == operatorId &&
            (tour.Status == TourStatus.Published ||
             (tour.Status == TourStatus.Approved && tour.PublishedAtUtc <= now)) &&
            tour.Schedules.Any(schedule =>
                schedule.Status == TourScheduleStatus.Scheduled &&
                schedule.StartAtUtc > now &&
                (!schedule.RegistrationDeadlineAtUtc.HasValue || schedule.RegistrationDeadlineAtUtc > now) &&
                schedule.ReservedCapacity < schedule.TotalCapacity), cancellationToken);

        // Count orders, not transaction attempts or passengers. A later refund does not erase
        // an order while it remains Confirmed/Completed; cancelled orders are excluded.
        var bookings = await db.Bookings.AsNoTracking().CountAsync(booking =>
            booking.TourSchedule.Tour.OperatorUserId == operatorId &&
            booking.BookedAtUtc >= from && booking.BookedAtUtc < until &&
            (booking.Status == BookingStatus.Confirmed || booking.Status == BookingStatus.Completed) &&
            db.PaymentTransactions.Any(payment => payment.BookingId == booking.Id &&
                payment.TransactionType == PaymentTransaction.TypePayment &&
                payment.Status == PaymentTransactionStatus.Success), cancellationToken);

        var coupons = await db.Vouchers.AsNoTracking().CountAsync(voucher =>
            voucher.OwnerOperatorUserId == operatorId && voucher.Status == VoucherStatus.Active &&
            voucher.ValidFromUtc <= now && now < voucher.ValidToUtc &&
            (!voucher.UsageLimit.HasValue || voucher.UsedCount < voucher.UsageLimit.Value), cancellationToken);

        var todayVietnam = DateOnly.FromDateTime(local.Date);
        var upcomingWindowEnd = new DateTimeOffset(
            todayVietnam.AddDays(7).ToDateTime(TimeOnly.MinValue), VietnamOffset).ToUniversalTime();
        var refundDueSoonEnd = now.AddHours(24);

        var upcomingDeparturesQuery = db.TourSchedules.AsNoTracking().Where(schedule =>
            schedule.Tour.OperatorUserId == operatorId &&
            schedule.Status == TourScheduleStatus.Scheduled &&
            schedule.StartAtUtc > now &&
            schedule.StartAtUtc < upcomingWindowEnd);

        var upcomingDepartureCount = await upcomingDeparturesQuery.CountAsync(cancellationToken);
        var nextDepartures = await upcomingDeparturesQuery
            .OrderBy(schedule => schedule.StartAtUtc)
            .ThenBy(schedule => schedule.Id)
            .Take(4)
            .Select(schedule => new OperatorUpcomingDepartureSummary(
                schedule.TourId,
                schedule.Id,
                schedule.Tour.Title,
                schedule.StartAtUtc))
            .ToListAsync(cancellationToken);

        var unscheduledTours = await db.Tours.AsNoTracking().CountAsync(tour =>
            tour.OperatorUserId == operatorId &&
            (tour.Status == TourStatus.Published ||
             (tour.Status == TourStatus.Approved && tour.PublishedAtUtc <= now)) &&
            !tour.Schedules.Any(schedule =>
                schedule.Status == TourScheduleStatus.Scheduled &&
                schedule.StartAtUtc > now), cancellationToken);

        var pendingPayments = await db.Bookings.AsNoTracking().CountAsync(booking =>
            booking.TourSchedule.Tour.OperatorUserId == operatorId &&
            booking.Status == BookingStatus.PendingPayment, cancellationToken);

        var pendingPayoutAmounts = await db.PayoutSettlements.AsNoTracking()
            .Where(settlement =>
                settlement.TourOperatorUserId == operatorId &&
                (settlement.Status == PayoutSettlementStatus.Scheduled ||
                 settlement.Status == PayoutSettlementStatus.Processing))
            .Select(settlement => settlement.PayoutAmount)
            .ToListAsync(cancellationToken);
        var pendingPayoutAmount = pendingPayoutAmounts.Sum();

        var refundsDueSoon = await (
            from refund in db.DirectRefundCases.AsNoTracking()
            join booking in db.Bookings.AsNoTracking() on refund.BookingId equals booking.Id
            where booking.TourSchedule.Tour.OperatorUserId == operatorId &&
                  refund.Status == DirectRefundCase.StatusAwaitingTransfer &&
                  refund.TransferDeadlineAtUtc != null &&
                  refund.TransferDeadlineAtUtc >= now &&
                  refund.TransferDeadlineAtUtc <= refundDueSoonEnd
            select refund.Id).CountAsync(cancellationToken);

        // Keep the report's own payment-period, settled payout, refund and commission semantics.
        var aggregate = await revenue.AggregateAsync(operatorId, monthStart,
            monthEndExclusive.AddDays(-1), RevenueGranularity, null, cancellationToken);

        return Result.Success(new OperatorDashboardMetricsResponse(
            activeTours,
            bookings,
            aggregate.Summary.NetAmount,
            coupons,
            now,
            monthStart,
            monthEndExclusive,
            upcomingDepartureCount,
            nextDepartures,
            unscheduledTours,
            pendingPayments,
            pendingPayoutAmount,
            refundsDueSoon));
    }

    private static Result<OperatorDashboardMetricsResponse> Denied() =>
        Result.Failure<OperatorDashboardMetricsResponse>(OperatorTourErrorCodes.AccessRequired,
            "An active approved Tour Operator account is required.");
}