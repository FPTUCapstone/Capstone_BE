using FluentAssertions;

using TripMate.Application.Features.Payouts.DailySettlement;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Payouts;

// DAILY-PAYOUT-TRANSFER, Task 6/7 (spec v6, PD-15, BR-144, BR-188, BR-189, BR-169, BR-175, PD-9A).
public sealed class DailyPayoutDebtAndAutoLockTests
{
    // 10:30 Vietnam time on 2026-11-09 -> 03:30 UTC.
    private static readonly DateTimeOffset AtRunTime = new(2026, 11, 9, 3, 30, 0, TimeSpan.Zero);

    private static DailyPayoutRunProcessor CreateProcessor(
        TestDbContext db, IPayoutTransferGateway gateway, DateTimeOffset nowUtc)
    {
        var clock = new PayoutTestHelpers.FixedClock(nowUtc);
        var retryProcessor = new DailyPayoutRetrySweepProcessor(db, gateway, clock, new DailyPayoutEligibilityReader(db));
        return new(db, new DailyPayoutEligibilityReader(db), retryProcessor, clock);
    }

    private static async Task SeedDebtAsync(TestDbContext db, long operatorId, decimal amount, DateTimeOffset incurredAtUtc)
    {
        db.TourOperatorDebts.Add(TourOperatorDebt.Create(operatorId, amount, incurredAtUtc, incurredAtUtc));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task RunIfDueAsync_OperatorWithOutstandingDebt_OffsetsItAgainstTheSettlement()
    {
        await using var db = TestDbContext.Create();
        await DailyPayoutTestFixture.SeedOperatorAsync(db, 7);
        await DailyPayoutTestFixture.SeedTourScheduleAsync(db, 1, 1, 7, AtRunTime.AddDays(10));
        await DailyPayoutTestFixture.SeedConfirmedBookingAsync(db, 1, 1, 2_000_000m, AtRunTime.AddHours(-25));
        await SeedDebtAsync(db, 7, amount: 500_000m, incurredAtUtc: AtRunTime.AddDays(-1));

        var processor = CreateProcessor(db, new SimulatedPayoutTransferGateway(new FixedOutcomeScenario(PayoutTransferOutcome.Succeeded)), AtRunTime);
        await processor.RunIfDueAsync(CancellationToken.None);

        var settlement = db.PayoutSettlements.Should().ContainSingle().Subject;
        settlement.DebtOffsetAmount.Should().Be(500_000m);
        settlement.PayoutAmount.Should().Be(900_000m, "Advance 1,400,000 minus the 500,000 debt offset");
    }

    [Fact]
    public async Task RunIfDueAsync_OperatorDebtUnrecoveredForFifteenDays_NoLongerLocksTheAccount()
    {
        await using var db = TestDbContext.Create();
        await DailyPayoutTestFixture.SeedOperatorAsync(db, 7);
        await SeedDebtAsync(db, 7, amount: 500_000m, incurredAtUtc: AtRunTime.AddDays(-16));

        var processor = CreateProcessor(db, new SimulatedPayoutTransferGateway(new FixedOutcomeScenario(PayoutTransferOutcome.Succeeded)), AtRunTime);
        await processor.RunIfDueAsync(CancellationToken.None);

        (await db.Users.FindAsync(7L))!.Status.Should().Be(AccountStatus.Active, "BR-189 was replaced by BR-216 and BR-217 (TM-246)");
        db.AuditLogs.Should().NotContain(audit => audit.ActionType == AuditActionTypes.TourOperatorAutoLocked);
    }
}