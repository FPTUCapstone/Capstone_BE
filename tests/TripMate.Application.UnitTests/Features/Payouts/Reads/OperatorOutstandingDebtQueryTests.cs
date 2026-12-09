using FluentAssertions;

using TripMate.Application.Features.Payouts.DailySettlement;
using TripMate.Application.Features.Payouts.DailySettlement.Reads;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Payouts.Reads;

// TM-246 (BR-189): a Tour Operator can see how long until unrecovered debt triggers the automatic lock.
public sealed class OperatorOutstandingDebtQueryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static GetOperatorOutstandingDebtQueryHandler CreateHandler(TestDbContext db, long? userId = 7, string role = nameof(UserRole.TourOperator)) =>
        new(db, new FakeCurrentUserService { UserId = userId, Role = role }, new PayoutTestHelpers.FixedClock(Now));

    private static async Task<TourOperatorDebt> AddDebtAsync(
        TestDbContext db, long operatorId, decimal amount, DateTimeOffset incurredAtUtc, decimal recovered = 0m)
    {
        var debt = TourOperatorDebt.Create(operatorId, amount, incurredAtUtc, incurredAtUtc);
        if (recovered > 0m)
            debt.Recover(recovered);
        db.TourOperatorDebts.Add(debt);
        await db.SaveChangesAsync();
        return debt;
    }

    [Fact]
    public async Task NoDebt_ReportsNoOutstandingDebt()
    {
        await using var db = TestDbContext.Create();

        var result = await CreateHandler(db).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.HasOutstandingDebt.Should().BeFalse();
        result.Value.OutstandingAmountVnd.Should().Be(0m);
        result.Value.OldestIncurredAtUtc.Should().BeNull();
        result.Value.AutoLockAtUtc.Should().BeNull();
        result.Value.DaysUntilAutoLock.Should().BeNull();
    }

    [Fact]
    public async Task RecentDebt_ReportsLockDateFifteenDaysAfterIncurred()
    {
        await using var db = TestDbContext.Create();
        var incurred = Now.AddDays(-3);
        await AddDebtAsync(db, 7, 500_000m, incurred);

        var result = await CreateHandler(db).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.HasOutstandingDebt.Should().BeTrue();
        result.Value.OutstandingAmountVnd.Should().Be(500_000m);
        result.Value.OldestIncurredAtUtc.Should().Be(incurred);
        result.Value.AutoLockAtUtc.Should().Be(incurred + DailyPayoutAutoLock.UnrecoveredDebtGracePeriod);
        result.Value.DaysUntilAutoLock.Should().Be(12);
    }

    [Fact]
    public async Task FullyRecoveredDebt_IsNotOutstanding()
    {
        await using var db = TestDbContext.Create();
        await AddDebtAsync(db, 7, 500_000m, Now.AddDays(-10), recovered: 500_000m);

        var result = await CreateHandler(db).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.Value.HasOutstandingDebt.Should().BeFalse();
        result.Value.OutstandingAmountVnd.Should().Be(0m);
    }

    [Fact]
    public async Task PartiallyRecoveredDebt_CountsOnlyTheRemainder()
    {
        await using var db = TestDbContext.Create();
        await AddDebtAsync(db, 7, 500_000m, Now.AddDays(-4), recovered: 200_000m);

        var result = await CreateHandler(db).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.Value.OutstandingAmountVnd.Should().Be(300_000m);
    }

    [Fact]
    public async Task SeveralDebts_SumsOutstandingAndUsesTheOldestForTheLockDate()
    {
        await using var db = TestDbContext.Create();
        var oldest = Now.AddDays(-9);
        await AddDebtAsync(db, 7, 100_000m, Now.AddDays(-2));
        await AddDebtAsync(db, 7, 300_000m, oldest);
        await AddDebtAsync(db, 7, 50_000m, Now.AddDays(-20), recovered: 50_000m);

        var result = await CreateHandler(db).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.Value.OutstandingAmountVnd.Should().Be(400_000m);
        result.Value.OldestIncurredAtUtc.Should().Be(oldest);
        result.Value.DaysUntilAutoLock.Should().Be(6);
    }

    [Fact]
    public async Task PartialDayRemaining_RoundsUp()
    {
        await using var db = TestDbContext.Create();
        // 14 days and 1 hour old: 23 hours left, which still counts as 1 day.
        await AddDebtAsync(db, 7, 100_000m, Now.AddDays(-14).AddHours(-1));

        var result = await CreateHandler(db).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.Value.DaysUntilAutoLock.Should().Be(1);
    }

    [Fact]
    public async Task DebtPastTheGracePeriod_ReportsZeroDaysNeverNegative()
    {
        await using var db = TestDbContext.Create();
        await AddDebtAsync(db, 7, 100_000m, Now.AddDays(-20));

        var result = await CreateHandler(db).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.Value.HasOutstandingDebt.Should().BeTrue();
        result.Value.DaysUntilAutoLock.Should().Be(0);
    }

    [Fact]
    public async Task OtherOperatorsDebt_IsNotVisible()
    {
        await using var db = TestDbContext.Create();
        await AddDebtAsync(db, 8, 900_000m, Now.AddDays(-5));

        var result = await CreateHandler(db, userId: 7).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.Value.HasOutstandingDebt.Should().BeFalse();
    }

    [Theory]
    [InlineData(nameof(UserRole.Staff))]
    [InlineData(nameof(UserRole.Traveler))]
    public async Task NonOperatorRole_IsForbidden(string role)
    {
        await using var db = TestDbContext.Create();

        var result = await CreateHandler(db, role: role).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(DailyPayoutErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Anonymous_IsForbidden()
    {
        await using var db = TestDbContext.Create();

        var result = await CreateHandler(db, userId: null).Handle(new GetOperatorOutstandingDebtQuery(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(DailyPayoutErrorCodes.Forbidden);
    }
}