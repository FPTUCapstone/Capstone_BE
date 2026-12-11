using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Bookings.DirectRefunds.Overdue;

public sealed class OverdueTransferLockOptions
{
    public const string SectionName = "OverdueTransferLock";

    /// <summary>Release date of BR-217. Transfers due before it never count toward the lock.</summary>
    public DateTimeOffset CountFromUtc { get; init; } = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
}

/// <summary>
/// TM-246 (BR-217): locks a Tour Operator with three or more overdue refund transfers within 90
/// days, ends its sessions (BR-175), audits the lock and notifies the operator and Administrators.
/// Safe to run repeatedly: a locked account is skipped, and transfers due before the last unlock
/// are not counted again.
/// </summary>
public sealed class OverdueRefundTransferLockProcessor(
    IApplicationDbContext dbContext,
    IDateTimeProvider clock,
    OverdueTransferLockOptions options,
    IUserUnlockLock userLock)
{
    public async Task<int> LockOverdueOperatorsAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset nowUtc = clock.UtcNow;
        var candidates = await Countable(dbContext, options, nowUtc)
            .GroupBy(transfer => transfer.OperatorUserId)
            .Where(group => group.Count() >= OverdueRefundTransfers.LockThreshold)
            .Select(group => group.Key)
            .ToListAsync(cancellationToken);

        int locked = 0;
        foreach (long operatorUserId in candidates)
        {
            if (await dbContext.ExecuteInSerializableTransactionAsync(
                    ct => TryLockAsync(operatorUserId, nowUtc, ct), cancellationToken))
                locked++;
        }

        return locked;
    }

    /// <summary>How many transfers currently count toward the operator's lock.</summary>
    public static async Task<int> CountAsync(
        IApplicationDbContext db, OverdueTransferLockOptions options, long operatorUserId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        DateTimeOffset? lastUnlockAtUtc = await db.AuditLogs.AsNoTracking()
            .Where(audit => audit.AffectedEntity == AuditEntityTypes.User
                && audit.AffectedEntityId == operatorUserId
                && audit.Result == AuditOutcome.Success
                && (audit.ActionType == AuditActionTypes.UserUnlock
                    || audit.ActionType == AuditActionTypes.UserAccountUnlocked
                    || audit.ActionType == AuditActionTypes.TourOperatorUnlocked))
            .MaxAsync(audit => (DateTimeOffset?)audit.CreatedAtUtc, cancellationToken);

        return await Countable(db, options, nowUtc)
            .Where(transfer => transfer.OperatorUserId == operatorUserId
                && (lastUnlockAtUtc == null || transfer.DeadlineAtUtc > lastUnlockAtUtc))
            .CountAsync(cancellationToken);
    }

    private static IQueryable<OverdueRefundTransfer> Countable(
        IApplicationDbContext db, OverdueTransferLockOptions options, DateTimeOffset nowUtc)
    {
        DateTimeOffset windowStart = nowUtc.AddDays(-OverdueRefundTransfers.LockWindowDays);
        DateTimeOffset countFrom = options.CountFromUtc;
        return OverdueRefundTransfers.All(db, nowUtc)
            .Where(transfer => transfer.DeadlineAtUtc > windowStart && transfer.DeadlineAtUtc >= countFrom);
    }

    private async Task<bool> TryLockAsync(long operatorUserId, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await userLock.AcquireTargetUserAsync(operatorUserId, ct);
        User? operatorUser = await dbContext.Users.SingleOrDefaultAsync(user => user.Id == operatorUserId, ct);
        if (operatorUser is not { Role: UserRole.TourOperator, Status: AccountStatus.Active }
            || await CountAsync(dbContext, options, operatorUserId, nowUtc, ct) < OverdueRefundTransfers.LockThreshold)
            return false;

        operatorUser.Lock(OverdueRefundTransfers.LockReason, nowUtc);
        await dbContext.RevokeAllRefreshTokensForUserAsync(operatorUserId, nowUtc, ct);
        dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
            actorUserId: null,
            AuditActionTypes.TourOperatorAutoLocked,
            AuditEntityTypes.User,
            operatorUserId,
            nowUtc,
            AuditOutcome.Success,
            reason: OverdueRefundTransfers.LockReason));

        Notify(operatorUserId, operatorUserId, "Tài khoản đơn vị tổ chức tour đã bị khóa",
            $"Tài khoản của bạn đã bị khóa vì có từ {OverdueRefundTransfers.LockThreshold} khoản chuyển tiền hoàn quá hạn 72 giờ trong {OverdueRefundTransfers.LockWindowDays} ngày. Vui lòng liên hệ TripMate để được hỗ trợ.",
            nowUtc);
        List<long> administratorIds = await dbContext.Users.AsNoTracking()
            .Where(user => user.Role == UserRole.Administrator && user.Status == AccountStatus.Active)
            .Select(user => user.Id)
            .ToListAsync(ct);
        foreach (long administratorId in administratorIds)
            Notify(administratorId, operatorUserId, "Đơn vị tổ chức tour bị khóa tự động",
                $"Tài khoản #{operatorUserId} ({operatorUser.FullName}) bị khóa vì quá hạn chuyển tiền hoàn (BR-217).",
                nowUtc);

        await dbContext.SaveChangesAsync(ct);
        return true;
    }

    private void Notify(long recipientUserId, long operatorUserId, string title, string body, DateTimeOffset nowUtc) =>
        dbContext.Notifications.Add(new Notification
        {
            UserId = recipientUserId,
            Channel = NotificationChannel.Push,
            Type = "TourOperatorAutoLocked",
            Title = title,
            Body = body,
            RelatedEntityType = AuditEntityTypes.User,
            RelatedEntityId = operatorUserId,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = nowUtc,
        });
}