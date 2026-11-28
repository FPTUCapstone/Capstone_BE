using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Admin.StatisticalReports.Common;
using TripMate.Application.Features.Admin.StatisticalReports.GetReport;
using TripMate.Application.Features.Bookings.DirectRefunds.Deadline;
using TripMate.Application.Features.Operator.Revenue.GetTours;
using TripMate.Application.Features.TravelGroups.GetMembers;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using static TripMate.Application.UnitTests.TestUtilities.OperatorRevenueTestFixtures;

namespace TripMate.Application.UnitTests.Uat;

/// <summary>
/// Automated BE Application Unit UAT tests closing Report 5 pending verification items:
/// UC-19 F3-TC8, UC-44 F11-TC9, UC-63 F4-TC4 & F4-TC9, and UC-67 F2-TC10.
/// </summary>
public sealed class Report5PendingUatUnitTests
{
    private sealed class FixedClock(DateTimeOffset utcNow) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
    }

    private sealed class ThrowingTransactionDbContext(DbContextOptions<TestDbContext> options)
        : TestDbContext(options), IApplicationDbContext
    {
        Task<T> IApplicationDbContext.ExecuteInSerializableTransactionAsync<T>(
            Func<CancellationToken, Task<T>> operation,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated transient storage outage.");
    }

    private sealed class DirectRefundDeadlineTestDbContext(DbContextOptions<TestDbContext> options)
        : TestDbContext(options), IApplicationDbContext
    {
        public DbSet<DirectRefundTransfer> DirectRefundTransfers => Set<DirectRefundTransfer>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<DirectRefundTransfer>().HasKey(t => t.Id);
        }
    }

    // [10] UC-19 F3-TC8: GetTravelGroupMembersQueryHandler surfaces generic retrieval failure cleanly
    [Fact]
    public async Task Uc19_GetTravelGroupMembers_NonDeadlockStorageFailure_PropagatesWithoutMasking()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase($"uat-uc19-{Guid.NewGuid():N}")
            .Options;
        await using var failingDb = new ThrowingTransactionDbContext(options);
        var handler = new GetTravelGroupMembersQueryHandler(
            failingDb,
            NullLogger<GetTravelGroupMembersQueryHandler>.Instance);

        var act = () => handler.Handle(new GetTravelGroupMembersQuery(1, 10), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Simulated transient storage outage*");
    }

    // [27] UC-44 F11-TC9: GetOperatorRevenueToursQueryHandler includes historical inactive tour alongside active tour
    [Fact]
    public async Task Uc44_GetOperatorRevenueTours_IncludesHistoricalInactiveTourWithIsActiveFalse()
    {
        await using var db = TestDbContext.Create();
        var now = new DateTimeOffset(2026, 11, 20, 4, 0, 0, TimeSpan.Zero);
        var operatorUser = await SeedApprovedOperatorAsync(db, 70);

        var activeTour = CreateTour(701, operatorUser.Id, "Active Ba Na Tour");
        var historicalTour = CreateTour(702, operatorUser.Id, "Archived Marble Mountain Tour");
        Set(historicalTour, nameof(Tour.Status), TourStatus.Inactive);
        db.AddRange(activeTour, historicalTour);
        await db.SaveChangesAsync();

        var handler = new GetOperatorRevenueToursQueryHandler(
            db,
            new FakeCurrentUserService { UserId = operatorUser.Id, Role = nameof(UserRole.TourOperator) },
            new FixedClock(now));

        var result = await handler.Handle(new GetOperatorRevenueToursQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(2);
        result.Value.Single(t => t.Id == 701).IsActive.Should().BeTrue();
        result.Value.Single(t => t.Id == 702).IsActive.Should().BeFalse();
    }

    // [30] UC-63 F4-TC4: GetStatisticalReportQueryHandler rejects open/non-closed period and unsupported scopes
    [Fact]
    public async Task Uc63_GetStatisticalReport_RejectsNonClosedPeriodAndUnsupportedScopes()
    {
        await using var db = TestDbContext.Create();
        var now = new DateTimeOffset(2026, 11, 20, 4, 0, 0, TimeSpan.Zero);
        var handler = new GetStatisticalReportQueryHandler(
            db,
            new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Administrator) },
            new FixedClock(now));

        var openPeriodResult = await handler.Handle(
            new GetStatisticalReportQuery("PLATFORM_REVENUE", "2026-11", "ALL", null, null),
            CancellationToken.None);
        openPeriodResult.IsFailure.Should().BeTrue();
        openPeriodResult.ErrorCode.Should().Be(StatisticalReportErrorCodes.PeriodNotClosed);

        var userGrowthScoped = await handler.Handle(
            new GetStatisticalReportQuery("USER_GROWTH", "2026-10", "TOUR_PACKAGE", null, null),
            CancellationToken.None);
        userGrowthScoped.IsFailure.Should().BeTrue();
        userGrowthScoped.ErrorCode.Should().Be(StatisticalReportErrorCodes.UnsupportedScope);

        var operatorPerfCommercial = await handler.Handle(
            new GetStatisticalReportQuery("OPERATOR_PERFORMANCE", "2026-10", "COMMERCIAL_SERVICE", null, null),
            CancellationToken.None);
        operatorPerfCommercial.IsFailure.Should().BeTrue();
        operatorPerfCommercial.ErrorCode.Should().Be(StatisticalReportErrorCodes.UnsupportedScope);

        var commercialWithDest = await handler.Handle(
            new GetStatisticalReportQuery("PLATFORM_REVENUE", "2026-10", "COMMERCIAL_SERVICE", null, DestinationId: 5),
            CancellationToken.None);
        commercialWithDest.IsFailure.Should().BeTrue();
        commercialWithDest.ErrorCode.Should().Be(StatisticalReportErrorCodes.UnsupportedScope);
    }

    // [32] UC-63 F4-TC9: Platform Revenue net commission (tour + service - refund reversal) and immutable snapshot reuse
    [Fact]
    public async Task Uc63_GetStatisticalReport_ComputesNetPlatformCommissionAndReusesImmutableSnapshot()
    {
        await using var db = TestDbContext.Create();
        var now = new DateTimeOffset(2026, 11, 20, 4, 0, 0, TimeSpan.Zero);
        var period = ClosedStatisticalPeriod.CreateSystemClosed(
            "2026-09", new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));
        db.ClosedStatisticalPeriods.Add(period);

        var operatorUser = await SeedApprovedOperatorAsync(db, 80, commissionRate: 10m);
        var tour = CreateTour(801, operatorUser.Id, "Son Tra Peninsula");
        db.Tours.Add(tour);
        await db.SaveChangesAsync();

        var schedule = CreateTourSchedule(802, tour.Id);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();

        // Paid tour booking: 2,000,000 VND @ 10% = 200,000 VND tour commission
        var booking = await SeedPaidBookingAsync(db, bookingId: 803, scheduleId: schedule.Id,
            totalAmount: 2_000_000m, succeededAtUtc: new DateTimeOffset(2026, 9, 10, 4, 0, 0, TimeSpan.Zero));
        var paymentTx = await db.PaymentTransactions.SingleAsync(p => p.BookingId == booking.Id);

        // Processed refund in same period: 500,000 VND @ 10% = 50,000 VND commission reversal
        var refund = (Refund)Activator.CreateInstance(typeof(Refund), nonPublic: true)!;
        Set(refund, nameof(Refund.Id), 804L);
        Set(refund, nameof(Refund.BookingId), booking.Id);
        Set(refund, nameof(Refund.TransactionId), paymentTx.Id);
        Set(refund, nameof(Refund.Amount), 500_000m);
        Set(refund, nameof(Refund.Status), RefundStatus.Processed);
        Set(refund, nameof(Refund.ProcessedAtUtc), (DateTimeOffset?)new DateTimeOffset(2026, 9, 15, 4, 0, 0, TimeSpan.Zero));
        db.Refunds.Add(refund);

        // Commercial service booking in same period: 80,000 VND service commission
        var serviceBooking = ServiceBooking.CreatePendingRequest(
            travelerUserId: 901, serviceId: 10,
            startAtUtc: new DateTimeOffset(2026, 9, 12, 2, 0, 0, TimeSpan.Zero),
            endAtUtc: null, quantity: 1, estimatedAmount: 800_000m,
            submittedAtUtc: new DateTimeOffset(2026, 9, 11, 2, 0, 0, TimeSpan.Zero));
        Set(serviceBooking, nameof(ServiceBooking.Status), ServiceBooking.Completed);
        Set(serviceBooking, nameof(ServiceBooking.CommissionAmount), 80_000m);
        db.ServiceBookings.Add(serviceBooking);
        await db.SaveChangesAsync();

        var handler = new GetStatisticalReportQueryHandler(
            db,
            new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Administrator) },
            new FixedClock(now));

        var first = await handler.Handle(
            new GetStatisticalReportQuery("PLATFORM_REVENUE", "2026-09", "ALL", null, null),
            CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        first.Value.Formula.Should().NotBeNull();
        first.Value.Formula!.TourCommission.Should().Be(200_000m);
        first.Value.Formula.ServiceCommission.Should().Be(80_000m);
        first.Value.Formula.RefundCommissionReversal.Should().Be(50_000m);
        first.Value.Formula.NetPlatformRevenue.Should().Be(230_000m);
        (await db.StatisticalReportSnapshots.CountAsync()).Should().Be(1);

        // Mutate underlying data after snapshot creation; second call must return the immutable snapshot.
        db.ServiceBookings.Remove(serviceBooking);
        await db.SaveChangesAsync();

        var second = await handler.Handle(
            new GetStatisticalReportQuery("PLATFORM_REVENUE", "2026-09", "ALL", null, null),
            CancellationToken.None);

        second.IsSuccess.Should().BeTrue();
        second.Value.Formula!.NetPlatformRevenue.Should().Be(230_000m);
    }

    // [35] UC-67 F2-TC10: DirectRefundDeadlineProcessor auto-completes >72h confirmation & flags overdue transfer
    [Fact]
    public async Task Uc67_DirectRefundDeadlineProcessor_AutoCompletesExpiredConfirmationAndFlagsOverdueTransfer()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase($"uat-uc67-{Guid.NewGuid():N}")
            .Options;
        await using var db = new DirectRefundDeadlineTestDbContext(options);
        var t0 = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

        // Case 1: Transfer reported at t0 -> confirmation deadline t0 + 72h (expired at t0 + 73h)
        var expiredConfirmCase = DirectRefundCase.Create(1001, DirectRefundCase.SourceToCancellation, 500_000, 500_000, t0);
        expiredConfirmCase.ConfirmRecipient("VCB", "0123456789", "NGUYEN VAN A", t0);
        expiredConfirmCase.MarkTransferReported(t0);

        // Case 2: Transfer reported at t0 + 24h -> confirmation deadline t0 + 96h (still within window at t0 + 73h)
        var activeConfirmCase = DirectRefundCase.Create(1002, DirectRefundCase.SourceToCancellation, 300_000, 300_000, t0);
        activeConfirmCase.ConfirmRecipient("VCB", "0123456788", "TRAN THI B", t0);
        activeConfirmCase.MarkTransferReported(t0.AddHours(24));

        // Case 3: AwaitingTransfer past 72h transfer deadline -> should be flagged overdue
        var overdueTransferCase = DirectRefundCase.Create(1003, DirectRefundCase.SourcePolicyCancellation, 400_000, 400_000, t0);
        overdueTransferCase.ConfirmRecipient("TCB", "0987654321", "LE VAN C", t0);

        db.DirectRefundCases.AddRange(expiredConfirmCase, activeConfirmCase, overdueTransferCase);
        await db.SaveChangesAsync();

        db.Set<DirectRefundTransfer>().AddRange(
            DirectRefundTransfer.Create(expiredConfirmCase.Id, 500_000, "FT-EXP-001", t0.AddMinutes(-10), t0, "VCB", "0123456789", "NGUYEN VAN A"),
            DirectRefundTransfer.Create(activeConfirmCase.Id, 300_000, "FT-ACT-002", t0.AddHours(23), t0.AddHours(24), "VCB", "0123456788", "TRAN THI B"));
        await db.SaveChangesAsync();

        var processor = new DirectRefundDeadlineProcessor(
            db,
            new FixedClock(t0.AddHours(73)),
            new DirectRefundDeadlineOptions { BatchSize = 50 });

        var autoCompletedCount = await processor.ProcessOverdueAsync(CancellationToken.None);

        autoCompletedCount.Should().Be(1);

        var reloadedExpired = await db.DirectRefundCases.SingleAsync(c => c.Id == expiredConfirmCase.Id);
        reloadedExpired.Status.Should().Be(DirectRefundCase.StatusCompleted);
        reloadedExpired.CompletionMethod.Should().Be(DirectRefundCase.MethodAutoCompletedAfter72Hours);

        var reloadedActive = await db.DirectRefundCases.SingleAsync(c => c.Id == activeConfirmCase.Id);
        reloadedActive.Status.Should().Be(DirectRefundCase.StatusAwaitingTravelerConfirmation);

        var reloadedOverdue = await db.DirectRefundCases.SingleAsync(c => c.Id == overdueTransferCase.Id);
        reloadedOverdue.Status.Should().Be(DirectRefundCase.StatusAwaitingTransfer);
        reloadedOverdue.IsOverdueFlag.Should().BeTrue();
    }
}