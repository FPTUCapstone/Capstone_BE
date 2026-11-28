using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Coupons.Lifecycle;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Coupons.Lifecycle;

/// <summary>
/// UC-39 F6-TC10 (BR-100): Verifies automatic voucher expiration and capacity exhaustion deactivation.
/// </summary>
public sealed class VoucherExpirationTrackerProcessorTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.FromHours(7));

    private sealed class FixedClock(DateTimeOffset utcNow) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
    }

    private static Voucher CreateVoucher(
        Tour tour,
        string code,
        DateTimeOffset validFromUtc,
        DateTimeOffset validToUtc,
        int? usageLimit = 5)
    {
        return Voucher.Create(
            ownerOperatorUserId: 7,
            code: code,
            name: $"Coupon {code}",
            discountType: VoucherDiscountType.Percentage,
            discountValue: 10m,
            maxDiscountAmount: 100_000m,
            minOrderAmount: 0m,
            usageLimit: usageLimit,
            usageLimitPerUser: 1,
            validFromUtc: validFromUtc,
            validToUtc: validToUtc,
            applicableTours: [tour],
            createdAtUtc: validFromUtc.AddDays(-1));
    }

    private static Tour CreateTour(long id = 1)
    {
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        tour.Id = id;
        return tour;
    }

    [Fact]
    public async Task ProcessDueVouchersAsync_MarksExpiredAndDeactivatesExhausted_WhilePreservingHealthyVouchers()
    {
        await using var db = TestDbContext.Create();
        var utcNow = Now.ToUniversalTime();
        var tour = CreateTour();

        var expiredVoucher = CreateVoucher(tour, "EXP01", utcNow.AddDays(-10), utcNow.AddMinutes(-1), usageLimit: 10);
        var boundaryExpiredVoucher = CreateVoucher(tour, "EXP02", utcNow.AddDays(-5), utcNow, usageLimit: 10);

        var exhaustedVoucher = CreateVoucher(tour, "EXH01", utcNow.AddDays(-2), utcNow.AddDays(5), usageLimit: 2);
        exhaustedVoucher.IncrementUsage();
        exhaustedVoucher.IncrementUsage();

        var almostExhaustedVoucher = CreateVoucher(tour, "ACT01", utcNow.AddDays(-2), utcNow.AddDays(5), usageLimit: 2);
        almostExhaustedVoucher.IncrementUsage();

        var unlimitedActiveVoucher = CreateVoucher(tour, "ACT02", utcNow.AddDays(-2), utcNow.AddDays(5), usageLimit: null);

        db.Vouchers.AddRange(
            expiredVoucher,
            boundaryExpiredVoucher,
            exhaustedVoucher,
            almostExhaustedVoucher,
            unlimitedActiveVoucher);
        await db.SaveChangesAsync();

        var processor = new VoucherExpirationTrackerProcessor(db, new FixedClock(utcNow));

        var firstRun = await processor.ProcessDueVouchersAsync(CancellationToken.None);

        firstRun.ExpiredCount.Should().Be(2);
        firstRun.ExhaustedCount.Should().Be(1);

        var all = await db.Vouchers.AsNoTracking().ToDictionaryAsync(v => v.Code);
        all["EXP01"].Status.Should().Be(VoucherStatus.Expired);
        all["EXP02"].Status.Should().Be(VoucherStatus.Expired);
        all["EXH01"].Status.Should().Be(VoucherStatus.Disabled);
        all["ACT01"].Status.Should().Be(VoucherStatus.Active);
        all["ACT02"].Status.Should().Be(VoucherStatus.Active);

        // Idempotent: second sweep at the same timestamp processes zero vouchers.
        var secondRun = await processor.ProcessDueVouchersAsync(CancellationToken.None);
        secondRun.ExpiredCount.Should().Be(0);
        secondRun.ExhaustedCount.Should().Be(0);
    }

    [Fact]
    public async Task ProcessDueVouchersAsync_ExpiredAndExhaustedVoucher_PrioritizesExpiredStatus()
    {
        await using var db = TestDbContext.Create();
        var utcNow = Now.ToUniversalTime();

        var both = CreateVoucher(CreateTour(), "BOTH01", utcNow.AddDays(-5), utcNow.AddHours(-2), usageLimit: 1);
        both.IncrementUsage();
        db.Vouchers.Add(both);
        await db.SaveChangesAsync();

        var processor = new VoucherExpirationTrackerProcessor(db, new FixedClock(utcNow));
        var result = await processor.ProcessDueVouchersAsync(CancellationToken.None);

        result.ExpiredCount.Should().Be(1);
        result.ExhaustedCount.Should().Be(0);
        (await db.Vouchers.AsNoTracking().SingleAsync()).Status.Should().Be(VoucherStatus.Expired);
    }

    [Fact]
    public async Task ProcessDueVouchersAsync_SkipsAlreadyDisabledOrExpiredVouchers()
    {
        await using var db = TestDbContext.Create();
        var utcNow = Now.ToUniversalTime();

        var disabled = CreateVoucher(CreateTour(), "DIS01", utcNow.AddDays(-5), utcNow.AddHours(-1), usageLimit: 1);
        disabled.Deactivate(utcNow.AddDays(-1));
        db.Vouchers.Add(disabled);
        await db.SaveChangesAsync();

        var processor = new VoucherExpirationTrackerProcessor(db, new FixedClock(utcNow));
        var result = await processor.ProcessDueVouchersAsync(CancellationToken.None);

        result.ExpiredCount.Should().Be(0);
        result.ExhaustedCount.Should().Be(0);
        (await db.Vouchers.AsNoTracking().SingleAsync()).Status.Should().Be(VoucherStatus.Disabled);
    }
}