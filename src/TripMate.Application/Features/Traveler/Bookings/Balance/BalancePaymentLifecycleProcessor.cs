using System.Globalization;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Balance;

/// <summary>
/// Processes DepositPaid bookings:
/// 1. Auto-cancels bookings whose balance settlement deadline has elapsed, forfeiting the deposit,
///    expiring any pending balance payment links, releasing TourSchedule capacity, auditing, and notifying.
/// 2. Sends idempotent balance settlement reminders at T-3d and T-1d before BalanceDueAtUtc.
/// Each booking runs in an isolated serializable transaction so one corrupt row never blocks others.
/// </summary>
public sealed class BalancePaymentLifecycleProcessor(
    IApplicationDbContext dbContext,
    IDateTimeProvider clock,
    TourBookingOptions options)
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private static readonly CultureInfo VietnamCulture = CultureInfo.GetCultureInfo("vi-VN");

    public async Task<BalanceLifecycleSweepResult> ProcessDueAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        var failures = new List<BalanceLifecycleFailure>();

        int forfeitedCount = await ProcessOverdueBookingsAsync(now, failures, cancellationToken);
        int remindedCount = await ProcessReminderBookingsAsync(now, failures, cancellationToken);

        return new BalanceLifecycleSweepResult(forfeitedCount, remindedCount, failures);
    }

    private async Task<int> ProcessOverdueBookingsAsync(
        DateTimeOffset now,
        List<BalanceLifecycleFailure> failures,
        CancellationToken cancellationToken)
    {
        List<long> overdueIds = await dbContext.Bookings.AsNoTracking()
            .Where(booking => booking.Status == BookingStatus.DepositPaid
                              && booking.BalanceDueAtUtc.HasValue
                              && booking.BalanceDueAtUtc.Value <= now)
            .OrderBy(booking => booking.Id)
            .Select(booking => booking.Id)
            .Take(options.BalanceLifecycleBatchSize)
            .ToListAsync(cancellationToken);

        int forfeitedCount = 0;
        foreach (long bookingId in overdueIds)
        {
            try
            {
                forfeitedCount += await dbContext.ExecuteInSerializableTransactionAsync(
                    token => ForfeitOverdueBookingAsync(bookingId, token),
                    cancellationToken);
            }
            catch (Exception exception)
            {
                dbContext.ClearTrackedEntities();
                failures.Add(new BalanceLifecycleFailure(bookingId, exception.GetType().Name));
            }
        }

        return forfeitedCount;
    }

    private async Task<int> ForfeitOverdueBookingAsync(long bookingId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        Booking? booking = await dbContext.Bookings
            .Include(candidate => candidate.TourSchedule)
            .ThenInclude(schedule => schedule.Tour)
            .SingleOrDefaultAsync(candidate => candidate.Id == bookingId
                                        && candidate.Status == BookingStatus.DepositPaid
                                        && candidate.BalanceDueAtUtc.HasValue
                                        && candidate.BalanceDueAtUtc.Value <= now,
                cancellationToken);
        if (booking is null || !booking.ForfeitDepositOnOverdue(now))
            return 0;

        List<PaymentTransaction> pendingTransactions = await dbContext.PaymentTransactions
            .Where(tx => tx.BookingId == booking.Id && tx.Status == PaymentTransactionStatus.Pending)
            .ToListAsync(cancellationToken);
        foreach (PaymentTransaction tx in pendingTransactions)
            tx.MarkExpired(null, now);

        if (booking.TourSchedule is not null && booking.TourSchedule.ReservedCapacity >= booking.Quantity)
            booking.TourSchedule.ReleaseCapacity(booking.Quantity);

        dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
            actorUserId: null,
            AuditActionTypes.BookingBalanceOverdueCancelled,
            AuditEntityTypes.Booking,
            booking.Id,
            now,
            AuditOutcome.Success,
            Booking.BalanceOverdueCancelReason));

        dbContext.Notifications.Add(new Notification
        {
            UserId = booking.TravelerUserId,
            Channel = NotificationChannel.InApp,
            Type = Notification.BalanceOverdueCancelledType,
            Title = "Đơn đặt tour đã bị hủy do quá hạn tất toán",
            Body = $"Đơn {booking.BookingCode} đã quá hạn tất toán số dư và bị hủy tự động. Tiền cọc {booking.PaidAmount.ToString("N0", VietnamCulture)} VNĐ không được hoàn lại theo điều khoản đặt cọc.",
            RelatedEntityType = Notification.BookingRelatedEntityType,
            RelatedEntityId = booking.Id,
            CreatedAtUtc = now,
        });

        long? operatorUserId = booking.TourSchedule?.Tour?.OperatorUserId;
        if (operatorUserId is > 0)
        {
            dbContext.Notifications.Add(new Notification
            {
                UserId = operatorUserId.Value,
                Channel = NotificationChannel.InApp,
                Type = Notification.BalanceOverdueCancelledType,
                Title = "Khách quá hạn tất toán số dư",
                Body = $"Đơn {booking.BookingCode} đã bị hủy tự động do quá hạn tất toán. Chỗ đã được mở lại và tiền cọc {booking.PaidAmount.ToString("N0", VietnamCulture)} VNĐ được giữ lại theo chính sách.",
                RelatedEntityType = Notification.BookingRelatedEntityType,
                RelatedEntityId = booking.Id,
                CreatedAtUtc = now,
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return 1;
    }

    private async Task<int> ProcessReminderBookingsAsync(
        DateTimeOffset now,
        List<BalanceLifecycleFailure> failures,
        CancellationToken cancellationToken)
    {
        DateTimeOffset firstWindowCutoff = now.Add(options.BalanceReminderFirstLead);
        List<long> candidateIds = await dbContext.Bookings.AsNoTracking()
            .Where(booking => booking.Status == BookingStatus.DepositPaid
                              && booking.BalanceDueAtUtc.HasValue
                              && booking.BalanceDueAtUtc.Value > now
                              && booking.BalanceDueAtUtc.Value <= firstWindowCutoff
                              && booking.BalanceReminderStage < Booking.BalanceReminderOneDay)
            .OrderBy(booking => booking.Id)
            .Select(booking => booking.Id)
            .Take(options.BalanceLifecycleBatchSize)
            .ToListAsync(cancellationToken);

        int remindedCount = 0;
        foreach (long bookingId in candidateIds)
        {
            try
            {
                remindedCount += await dbContext.ExecuteInSerializableTransactionAsync(
                    token => SendReminderIfDueAsync(bookingId, token),
                    cancellationToken);
            }
            catch (Exception exception)
            {
                dbContext.ClearTrackedEntities();
                failures.Add(new BalanceLifecycleFailure(bookingId, exception.GetType().Name));
            }
        }

        return remindedCount;
    }

    private async Task<int> SendReminderIfDueAsync(long bookingId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        Booking? booking = await dbContext.Bookings
            .SingleOrDefaultAsync(candidate => candidate.Id == bookingId
                                        && candidate.Status == BookingStatus.DepositPaid
                                        && candidate.BalanceDueAtUtc.HasValue
                                        && candidate.BalanceDueAtUtc.Value > now,
                cancellationToken);
        if (booking is null || !booking.BalanceDueAtUtc.HasValue)
            return 0;

        TimeSpan remaining = booking.BalanceDueAtUtc.Value - now;
        byte targetStage;
        string title;
        string dueText = booking.BalanceDueAtUtc.Value.ToOffset(VietnamOffset).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + " (giờ Việt Nam)";
        string body;

        if (remaining <= options.BalanceReminderFinalLead && booking.BalanceReminderStage < Booking.BalanceReminderOneDay)
        {
            targetStage = Booking.BalanceReminderOneDay;
            title = "Nhắc gấp: Sắp hết hạn tất toán số dư tour";
            body = $"Đơn {booking.BookingCode} còn số dư {booking.BalanceAmount.ToString("N0", VietnamCulture)} VNĐ cần tất toán trước {dueText}. Sau hạn này đơn sẽ tự động hủy và mất tiền cọc.";
        }
        else if (remaining <= options.BalanceReminderFirstLead && booking.BalanceReminderStage < Booking.BalanceReminderThreeDays)
        {
            targetStage = Booking.BalanceReminderThreeDays;
            title = "Nhắc hạn tất toán số dư đặt tour";
            body = $"Đơn {booking.BookingCode} còn số dư {booking.BalanceAmount.ToString("N0", VietnamCulture)} VNĐ cần tất toán trước {dueText} để hoàn tất xác nhận và nhận vé điện tử QR.";
        }
        else
        {
            return 0;
        }

        if (!booking.MarkBalanceReminderSent(targetStage))
            return 0;

        dbContext.Notifications.Add(new Notification
        {
            UserId = booking.TravelerUserId,
            Channel = NotificationChannel.InApp,
            Type = Notification.BalanceReminderType,
            Title = title,
            Body = body,
            RelatedEntityType = Notification.BookingRelatedEntityType,
            RelatedEntityId = booking.Id,
            CreatedAtUtc = now,
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return 1;
    }
}

public sealed record BalanceLifecycleSweepResult(
    int ForfeitedCount,
    int RemindedCount,
    IReadOnlyList<BalanceLifecycleFailure> Failures);

public sealed record BalanceLifecycleFailure(long BookingId, string ExceptionType);