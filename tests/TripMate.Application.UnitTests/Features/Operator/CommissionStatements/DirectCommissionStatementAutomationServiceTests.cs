using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Operator.CommissionStatements;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Operator.CommissionStatements;

public sealed class DirectCommissionStatementAutomationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(int month, int day = 15) => new(2026, month, day, 0, 0, 0, TimeSpan.Zero);
    private static TestDbContext Db() => new(new DbContextOptionsBuilder<TestDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static DirectCommissionStatementAutomationService Service(TestDbContext db) => new(db, new FakeDateTimeProvider { UtcNow = Now });

    [Fact]
    public async Task GeneratesAStatementForAnEligibleOperatorAndDefaultsToThePreviousClosedMonth()
    {
        await using var db = Db();
        await Owner(db, 10);
        await Booking(db, 10, At(10));

        var summary = await Service(db).GenerateStatementsAsync();

        Assert.Equal("2026-10", summary.Period);
        Assert.Equal(1, summary.GeneratedCount);
        Assert.Equal(0, summary.SkippedCount);
        Assert.Equal(0, summary.FailedCount);
        var statement = await db.DirectCommissionStatements.SingleAsync();
        Assert.Equal(10L, statement.TourOperatorUserId);
        Assert.Equal(10000, statement.CommissionAmountVnd);
    }

    [Fact]
    public async Task SkipsAnOperatorWithNoEligibleBaseWithoutLoggingAFailure()
    {
        await using var db = Db();
        await Owner(db, 10);

        var summary = await Service(db).GenerateStatementsAsync("2026-10");

        Assert.Equal(0, summary.GeneratedCount);
        Assert.Equal(1, summary.SkippedCount);
        Assert.Equal(0, summary.FailedCount);
        Assert.Empty(db.DirectCommissionStatements);
        Assert.Empty(db.AuditLogs.Where(a => a.ActionType == DirectCommissionStatementAutomationService.AutoIssueFailedActionType));
    }

    [Fact]
    public async Task SkipsAnOperatorWithAnInvalidRateAndRecordsAnAuditLogEntry()
    {
        await using var db = Db();
        await Owner(db, 10, commissionRate: 0);
        await Booking(db, 10, At(10));

        var summary = await Service(db).GenerateStatementsAsync("2026-10");

        Assert.Equal(0, summary.GeneratedCount);
        Assert.Equal(0, summary.SkippedCount);
        Assert.Equal(1, summary.FailedCount);
        Assert.Empty(db.DirectCommissionStatements);
        var audit = await db.AuditLogs.SingleAsync(a => a.ActionType == DirectCommissionStatementAutomationService.AutoIssueFailedActionType);
        Assert.Null(audit.ActorUserId);
        Assert.Equal(AuditOutcome.Failure, audit.Result);
    }

    [Fact]
    public async Task ReRunningTheSamePeriodIsIdempotentAndDoesNotDuplicateTheStatementOrAuditNoise()
    {
        await using var db = Db();
        await Owner(db, 10);
        await Booking(db, 10, At(10));

        var first = await Service(db).GenerateStatementsAsync("2026-10");
        var second = await Service(db).GenerateStatementsAsync("2026-10");

        Assert.Equal(1, first.GeneratedCount);
        Assert.Equal(0, second.GeneratedCount);
        Assert.Equal(1, second.SkippedCount); // duplicate_period is a silent skip, not a failure.
        Assert.Single(await db.DirectCommissionStatements.ToListAsync());
        Assert.Empty(db.AuditLogs.Where(a => a.ActionType == DirectCommissionStatementAutomationService.AutoIssueFailedActionType));
    }

    [Fact]
    public async Task OneOperatorThrowingDoesNotStopTheBatchFromProcessingTheRest()
    {
        await using var db = Db();
        await Owner(db, 10);
        await Booking(db, 10, At(10));
        await Owner(db, 11);
        await Booking(db, 11, At(10));
        db.SerializableTransactionCompletionFailureFactory = _ => new InvalidOperationException("simulated transient failure");

        // Both operators' issuance attempts run inside ExecuteInSerializableTransactionAsync, which the
        // fake fails on every call here — exercising the per-operator catch without stopping the loop.
        var summary = await Service(db).GenerateStatementsAsync("2026-10");

        Assert.Equal(0, summary.GeneratedCount);
        Assert.Equal(2, summary.FailedCount);
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.ActionType == DirectCommissionStatementAutomationService.AutoIssueFailedActionType));
    }

    [Fact]
    public async Task FailedIssuanceDoesNotLeakTrackedRowsIntoTheFailureAuditOrNextOperator()
    {
        await using var db = Db();
        await Owner(db, 10);
        await Booking(db, 10, At(10));
        await Owner(db, 11);
        await Booking(db, 11, At(10));
        db.SaveChangesFailureFactory = () => db.ChangeTracker.Entries<DirectCommissionStatement>()
            .Any(entry => entry.State == EntityState.Added && entry.Entity.TourOperatorUserId == 10)
                ? new DbUpdateException("Rejected first operator statement") : null;

        var summary = await Service(db).GenerateStatementsAsync("2026-10");

        Assert.Equal(1, summary.GeneratedCount);
        Assert.Equal(1, summary.FailedCount);
        Assert.Equal(11L, (await db.DirectCommissionStatements.SingleAsync()).TourOperatorUserId);
        Assert.Single(await db.AuditLogs.Where(a => a.ActionType == DirectCommissionStatementAutomationService.AutoIssueFailedActionType).ToListAsync());
    }

    [Fact]
    public async Task LongFailureReasonIsBoundedAndDoesNotStopTheNextOperator()
    {
        await using var db = Db();
        await Owner(db, 10);
        await Booking(db, 10, At(10));
        await Owner(db, 11);
        await Booking(db, 11, At(10));
        db.SaveChangesFailureFactory = () => db.ChangeTracker.Entries<DirectCommissionStatement>()
            .Any(entry => entry.State == EntityState.Added && entry.Entity.TourOperatorUserId == 10)
                ? new InvalidOperationException(new string('x', AuditLog.ReasonMaxLength + 1)) : null;

        var summary = await Service(db).GenerateStatementsAsync("2026-10");

        Assert.Equal(1, summary.GeneratedCount);
        Assert.Equal(1, summary.FailedCount);
        var audit = await db.AuditLogs.SingleAsync(a => a.ActionType == DirectCommissionStatementAutomationService.AutoIssueFailedActionType);
        Assert.Equal(AuditLog.ReasonMaxLength, audit.Reason!.Length);
        Assert.Equal(11L, (await db.DirectCommissionStatements.SingleAsync()).TourOperatorUserId);
    }

    [Fact]
    public async Task RequestedCancellationPropagatesWithoutRecordingAnOperatorFailure()
    {
        await using var db = Db();
        await Owner(db, 10);
        await Booking(db, 10, At(10));
        using var cancellation = new CancellationTokenSource();
        db.SaveChangesFailureFactory = () =>
        {
            cancellation.Cancel();
            return new OperationCanceledException(cancellation.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(db).GenerateStatementsAsync("2026-10", cancellation.Token));

        Assert.DoesNotContain(db.ChangeTracker.Entries<AuditLog>(),
            entry => entry.Entity.ActionType == DirectCommissionStatementAutomationService.AutoIssueFailedActionType);
    }

    [Fact]
    public async Task PastDueStatementIsMarkedOverdueAndQueuesExactlyOneReminder()
    {
        await using var db = Db();
        await OwnerWithUser(db, 10);
        var statement = DirectCommissionStatement.Issue("DCO-000010-2026-10", 10, "2026-10", 100000, .1m, 10000, new(2026, 10, 1), At(10, 1));
        db.DirectCommissionStatements.Add(statement);
        await db.SaveChangesAsync();

        var summary = await Service(db).ProcessOverdueStatementsAsync();

        Assert.Equal(1, summary.MarkedOverdueCount);
        var updated = await db.DirectCommissionStatements.SingleAsync();
        Assert.Equal(DirectCommissionStatement.StatusOverdue, updated.Status);
        var notification = await db.Notifications.SingleAsync();
        Assert.Equal(10L, notification.UserId);
        Assert.Equal(DirectCommissionStatementAutomationService.OverdueReminderNotificationType, notification.Type);
        Assert.Equal(nameof(DirectCommissionStatement), notification.RelatedEntityType);
        Assert.Equal(statement.Id, notification.RelatedEntityId);
    }

    [Fact]
    public async Task SecondRunDoesNotQueueADuplicateReminder()
    {
        await using var db = Db();
        await OwnerWithUser(db, 10);
        db.DirectCommissionStatements.Add(DirectCommissionStatement.Issue("DCO-000010-2026-10", 10, "2026-10", 100000, .1m, 10000, new(2026, 10, 1), At(10, 1)));
        await db.SaveChangesAsync();

        var first = await Service(db).ProcessOverdueStatementsAsync();
        var second = await Service(db).ProcessOverdueStatementsAsync();

        Assert.Equal(1, first.MarkedOverdueCount);
        Assert.Equal(0, second.MarkedOverdueCount); // already Overdue, so it no longer matches the Issued/PaymentReported filter.
        Assert.Single(await db.Notifications.ToListAsync());
    }

    [Fact]
    public async Task PaidStatementIsNeverTouched()
    {
        await using var db = Db();
        await OwnerWithUser(db, 10);
        var statement = DirectCommissionStatement.Issue("DCO-000010-2026-10", 10, "2026-10", 100000, .1m, 10000, new(2026, 10, 1), At(10, 1));
        statement.MarkPaid(10000, At(10, 5), At(10, 5));
        db.DirectCommissionStatements.Add(statement);
        await db.SaveChangesAsync();

        var summary = await Service(db).ProcessOverdueStatementsAsync();

        Assert.Equal(0, summary.MarkedOverdueCount);
        Assert.Equal(DirectCommissionStatement.StatusPaid, (await db.DirectCommissionStatements.SingleAsync()).Status);
        Assert.Empty(db.Notifications);
    }

    [Fact]
    public async Task OverdueProcessingNeverLocksTheAccountOrRevokesSessions()
    {
        await using var db = Db();
        var user = await OwnerWithUser(db, 10);
        db.RefreshTokens.Add(new RefreshToken { UserId = 10, TokenHash = "session-1", ExpiresAtUtc = Now.AddDays(30) });
        db.DirectCommissionStatements.Add(DirectCommissionStatement.Issue("DCO-000010-2026-10", 10, "2026-10", 100000, .1m, 10000, new(2026, 10, 1), At(10, 1)));
        await db.SaveChangesAsync();

        // 2026-11-02 is almost a month past due (2026-10-08); the Service Provider flow would already
        // have locked the account by day 15 overdue. This flow must never do that.
        await Service(db).ProcessOverdueStatementsAsync();

        var reloadedUser = await db.Users.SingleAsync(u => u.Id == 10);
        Assert.Equal(AccountStatus.Active, reloadedUser.Status);
        var token = await db.RefreshTokens.SingleAsync(t => t.TokenHash == "session-1");
        Assert.Null(token.RevokedAtUtc);
        Assert.Empty(db.AuditLogs.Where(a => a.AffectedEntityId == user.Id));
    }

    private static async Task<User> OwnerWithUser(TestDbContext db, long userId, decimal commissionRate = 10)
    {
        var user = new User
        {
            Id = userId,
            FullName = "Test Operator",
            Email = $"operator{userId}@test.com",
            PhoneNumber = "0900000000",
            PasswordHash = "hash",
            Role = UserRole.TourOperator,
            Status = AccountStatus.Active,
        };
        db.Users.Add(user);
        db.OperatorProfiles.Add(new OperatorProfile { UserId = userId, CommissionRate = commissionRate });
        await db.SaveChangesAsync();
        return user;
    }

    private static async Task Owner(TestDbContext db, long userId, decimal commissionRate = 10)
    {
        db.OperatorProfiles.Add(new OperatorProfile { UserId = userId, CommissionRate = commissionRate });
        await db.SaveChangesAsync();
    }

    private static async Task<TripMate.Domain.Entities.Booking> Booking(TestDbContext db, long operatorUserId, DateTimeOffset end, long amount = 100000)
    {
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), true)!;
        Set(tour, nameof(Tour.OperatorUserId), operatorUserId); Set(tour, nameof(Tour.Title), "Test tour");
        db.Tours.Add(tour);
        await db.SaveChangesAsync();
        var schedule = TourSchedule.Create(end.AddHours(-2), end, "Test meeting", 10, end.AddDays(-5));
        Set(schedule, nameof(TourSchedule.TourId), tour.Id);
        db.TourSchedules.Add(schedule);
        await db.SaveChangesAsync();
        var booking = TripMate.Domain.Entities.Booking.Create(20, schedule.Id, 1, amount, BookingStatus.Completed, PaymentStatus.Paid);
        Set(booking, nameof(TripMate.Domain.Entities.Booking.PaymentFlow), PaymentFlow.OperatorDirect);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        var payment = PaymentTransaction.Create(booking.Id, PaymentGateway.Mock, amount, booking.Id, end.AddDays(-1));
        payment.MarkSuccess("TEST", null, end.AddDays(-1), .1m);
        db.PaymentTransactions.Add(payment);
        await db.SaveChangesAsync();
        return booking;
    }

    private static void Set(object value, string property, object data) => value.GetType().GetProperty(property)!.SetValue(value, data);
}