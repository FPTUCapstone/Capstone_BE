using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Coupons.Lifecycle;

public sealed record VoucherExpirationSweepResult(int ExpiredCount, int ExhaustedCount);

/// <summary>
/// UC-39 (BR-100): Automatically marks Active vouchers past ValidToUtc as Expired
/// and deactivates Active vouchers whose UsedCount has reached UsageLimit.
/// </summary>
public sealed class VoucherExpirationTrackerProcessor(
    IApplicationDbContext db,
    IDateTimeProvider clock)
{
    public async Task<VoucherExpirationSweepResult> ProcessDueVouchersAsync(CancellationToken cancellationToken)
    {
        var nowUtc = clock.UtcNow;

        return await db.ExecuteInTransactionAsync(async ct =>
        {
            var candidates = await db.Vouchers
                .Where(v => v.Status == VoucherStatus.Active
                    && (v.ValidToUtc <= nowUtc
                        || (v.UsageLimit != null && v.UsedCount >= v.UsageLimit)))
                .ToListAsync(ct);

            if (candidates.Count == 0)
                return new VoucherExpirationSweepResult(0, 0);

            int expiredCount = 0;
            int exhaustedCount = 0;
            foreach (var voucher in candidates)
            {
                if (voucher.ValidToUtc <= nowUtc)
                {
                    voucher.MarkExpired(nowUtc);
                    expiredCount++;
                }
                else if (voucher.UsageLimit.HasValue && voucher.UsedCount >= voucher.UsageLimit.Value)
                {
                    voucher.Deactivate(nowUtc);
                    exhaustedCount++;
                }
            }

            await db.SaveChangesAsync(ct);
            return new VoucherExpirationSweepResult(expiredCount, exhaustedCount);
        }, cancellationToken);
    }
}