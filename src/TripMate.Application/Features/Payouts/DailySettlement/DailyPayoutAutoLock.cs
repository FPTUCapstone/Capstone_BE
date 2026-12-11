namespace TripMate.Application.Features.Payouts.DailySettlement;

/// <summary>
/// The 15-day grace period of the retired BR-189. Since TM-246 it no longer locks an account
/// (BR-217 does, see OverdueRefundTransferLockProcessor). It still bounds the unlock check for an
/// account with an unrecovered debt and the dates of the outstanding-debt endpoint.
/// </summary>
public static class DailyPayoutAutoLock
{
    public static readonly TimeSpan UnrecoveredDebtGracePeriod = TimeSpan.FromDays(15);
}