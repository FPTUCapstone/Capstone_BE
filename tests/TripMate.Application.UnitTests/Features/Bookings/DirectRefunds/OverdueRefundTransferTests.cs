using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Admin.UserAccounts;
using TripMate.Application.Features.Admin.Users.Common;
using TripMate.Application.Features.Admin.Users.Unlock;
using TripMate.Application.Features.Bookings.DirectRefunds.Common;
using TripMate.Application.Features.Bookings.DirectRefunds.Overdue;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Application.Features.Traveler.Bookings.Create;
using TripMate.Application.Features.Traveler.Bookings.Expiry;
using TripMate.Application.Features.Traveler.Bookings.Quote;
using TripMate.Application.UnitTests.Features.Traveler.Bookings;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Bookings.DirectRefunds;

/// <summary>TM-246: BR-216 (suspend new bookings) and BR-217 (automatic lock) for refund transfers
/// the Tour Operator did not report within 72 hours.</summary>
public sealed class OverdueRefundTransferTests
{
    private const long OperatorId = 7;
    private const long OtherOperatorId = 8;
    private const long TravelerId = 1;
    private const long StaffId = 50;
    private const long AdministratorId = 60;
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly OverdueTransferLockOptions Options = new() { CountFromUtc = Now.AddDays(-365) };

    // ---- 72-hour rule -------------------------------------------------------------------------

    [Fact]
    public void ReportingAfterTheDeadline_MarksTheCaseOverdueEvenIfNoSweepRanYet()
    {
        var late = AwaitingTransfer(1, Now.AddHours(-73));
        var onTime = AwaitingTransfer(2, Now.AddHours(-72));

        late.MarkTransferReported(Now);
        onTime.MarkTransferReported(Now);

        late.IsOverdueFlag.Should().BeTrue();
        onTime.IsOverdueFlag.Should().BeFalse();
    }

    // ---- BR-216 -------------------------------------------------------------------------------

    [Fact]
    public async Task OneOverdueTransfer_SuspendsQuoteAndCreateForThatOperatorOnly()
    {
        await using var db = await SeedAsync();
        await AddCaseAsync(db, OperatorId, deadline: Now.AddMinutes(-1));

        (await QuoteAsync(db, OperatorId)).ErrorCode.Should().Be(TourBookingErrorCodes.OperatorBookingsSuspended);
        (await CreateAsync(db, OperatorId)).ErrorCode.Should().Be(TourBookingErrorCodes.OperatorBookingsSuspended);
        (await QuoteAsync(db, OtherOperatorId)).IsSuccess.Should().BeTrue();
        (await CreateAsync(db, OtherOperatorId)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task TransferStillWithinItsDeadline_DoesNotSuspendBookings()
    {
        await using var db = await SeedAsync();
        await AddCaseAsync(db, OperatorId, deadline: Now.AddMinutes(1));

        (await QuoteAsync(db, OperatorId)).IsSuccess.Should().BeTrue();
        (await CreateAsync(db, OperatorId)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task OverdueTransfer_SuspendsUntilItIsConfirmedNotOnlyReported()
    {
        await using var db = await SeedAsync();
        var refund = await AddCaseAsync(db, OperatorId, deadline: Now.AddHours(-1));
        refund.MarkTransferReported(Now);
        await db.SaveChangesAsync();
        (await QuoteAsync(db, OperatorId)).ErrorCode.Should().Be(TourBookingErrorCodes.OperatorBookingsSuspended);

        refund.Complete(DirectRefundCase.MethodTravelerConfirmed, "1.0", Now);
        await db.SaveChangesAsync();

        (await QuoteAsync(db, OperatorId)).IsSuccess.Should().BeTrue();
    }

    // ---- UC-82 (Overdue Monthly Commission Invoice) -------------------------------------------

    [Fact]
    public async Task OverdueCommissionInvoice_SuspendsQuoteAndCreateUntilPaid()
    {
        await using var db = await SeedAsync();
        // Now is 2027-03-01 00:00Z (2027-03-01 07:00 VN). IssueDate 2027-02-21 -> DueDate 2027-02-28 (< 2027-03-01).
        var statement = DirectCommissionStatement.Issue(
            "COM-202701-OP7", OperatorId, "2027-01", 1_000_000L, 0.10m, 100_000L,
            new DateOnly(2027, 2, 21), Now.AddDays(-8));
        db.DirectCommissionStatements.Add(statement);
        await db.SaveChangesAsync();

        (await QuoteAsync(db, OperatorId)).ErrorCode.Should().Be(TourBookingErrorCodes.OperatorBookingsSuspended);
        (await CreateAsync(db, OperatorId)).ErrorCode.Should().Be(TourBookingErrorCodes.OperatorBookingsSuspended);
        (await QuoteAsync(db, OtherOperatorId)).IsSuccess.Should().BeTrue();
        (await CreateAsync(db, OtherOperatorId)).IsSuccess.Should().BeTrue();

        statement.MarkPaid(100_000L, Now, Now);
        await db.SaveChangesAsync();

        (await QuoteAsync(db, OperatorId)).IsSuccess.Should().BeTrue();
        (await CreateAsync(db, OperatorId)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task NotYetDueOrZeroAmountCommissionInvoice_DoesNotSuspendBookings()
    {
        await using var db = await SeedAsync();
        // IssueDate 2027-02-22 -> DueDate 2027-03-01 (today in VN, still payable).
        var dueToday = DirectCommissionStatement.Issue(
            "COM-202701-OP7", OperatorId, "2027-01", 1_000_000L, 0.10m, 100_000L,
            new DateOnly(2027, 2, 22), Now.AddDays(-7));
        // Overdue date, but 0 VND owed.
        var zeroOverdue = DirectCommissionStatement.Issue(
            "COM-202701-OP8", OtherOperatorId, "2027-01", 0L, 0.10m, 0L,
            new DateOnly(2027, 2, 1), Now.AddDays(-28));
        db.DirectCommissionStatements.AddRange(dueToday, zeroOverdue);
        await db.SaveChangesAsync();

        (await QuoteAsync(db, OperatorId)).IsSuccess.Should().BeTrue();
        (await CreateAsync(db, OperatorId)).IsSuccess.Should().BeTrue();
        (await QuoteAsync(db, OtherOperatorId)).IsSuccess.Should().BeTrue();
        (await CreateAsync(db, OtherOperatorId)).IsSuccess.Should().BeTrue();
    }

    // ---- BR-217 -------------------------------------------------------------------------------

    [Fact]
    public async Task TwoOverdueTransfers_DoNotLock()
    {
        await using var db = await SeedAsync();
        await AddCasesAsync(db, OperatorId, 2, Now.AddDays(-1));

        (await SweepAsync(db)).Should().Be(0);

        (await db.Users.FindAsync(OperatorId))!.Status.Should().Be(AccountStatus.Active);
    }

    [Fact]
    public async Task ThreeOverdueTransfers_LockRevokeSessionsAuditAndNotifyOnce()
    {
        await using var db = await SeedAsync();
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = OperatorId,
            TokenHash = "hash",
            ExpiresAtUtc = Now.AddDays(30),
            CreatedAtUtc = Now.AddDays(-1),
        });
        await db.SaveChangesAsync();
        await AddCasesAsync(db, OperatorId, 3, Now.AddDays(-1));
        await AddCasesAsync(db, OtherOperatorId, 2, Now.AddDays(-1));

        (await SweepAsync(db)).Should().Be(1);
        (await SweepAsync(db)).Should().Be(0, "an account that is already locked is left alone");

        var locked = (await db.Users.FindAsync(OperatorId))!;
        locked.Status.Should().Be(AccountStatus.Locked);
        locked.LockReason.Should().Be(OverdueRefundTransfers.LockReason);
        (await db.Users.FindAsync(OtherOperatorId))!.Status.Should().Be(AccountStatus.Active);
        db.RefreshTokens.Single().RevokedAtUtc.Should().Be(Now);
        db.AuditLogs.Should().ContainSingle(audit => audit.ActionType == AuditActionTypes.TourOperatorAutoLocked
            && audit.AffectedEntityId == OperatorId && audit.ActorUserId == null);
        db.Notifications.Select(notification => notification.UserId)
            .Should().BeEquivalentTo([OperatorId, AdministratorId]);
    }

    [Fact]
    public async Task CompletedButLateTransfers_StillCountWithinNinetyDays()
    {
        await using var db = await SeedAsync();
        foreach (var refund in await AddCasesAsync(db, OperatorId, 3, Now.AddDays(-89)))
        {
            refund.MarkTransferReported(Now.AddDays(-80));
            refund.Complete(DirectRefundCase.MethodTravelerConfirmed, "1.0", Now.AddDays(-79));
        }
        await db.SaveChangesAsync();

        (await SweepAsync(db)).Should().Be(1);
    }

    [Fact]
    public async Task TransfersOlderThanNinetyDays_AreNotCounted()
    {
        await using var db = await SeedAsync();
        await AddCasesAsync(db, OperatorId, 1, Now.AddDays(-90));
        await AddCasesAsync(db, OperatorId, 2, Now.AddDays(-1));

        (await SweepAsync(db)).Should().Be(0);
    }

    [Fact]
    public async Task TransfersDueBeforeTheReleaseDate_AreNotCountedTowardTheLockButStillSuspendBookings()
    {
        await using var db = await SeedAsync();
        await AddCasesAsync(db, OperatorId, 4, Now.AddDays(-2));
        var options = new OverdueTransferLockOptions { CountFromUtc = Now.AddDays(-1) };

        (await SweepAsync(db, options)).Should().Be(0);
        (await QuoteAsync(db, OperatorId)).ErrorCode.Should().Be(TourBookingErrorCodes.OperatorBookingsSuspended);
    }

    [Fact]
    public async Task AfterAnUnlock_OnlyLaterOverdueTransfersCount()
    {
        await using var db = await SeedAsync();
        await AddCasesAsync(db, OperatorId, 3, Now.AddDays(-10));
        db.AuditLogs.Add(AuditLog.CreateRecordedOutcome(AdministratorId, AuditActionTypes.UserUnlock,
            AuditEntityTypes.User, OperatorId, Now.AddDays(-5), AuditOutcome.Success, reason: "Settled"));
        await db.SaveChangesAsync();
        (await SweepAsync(db)).Should().Be(0);

        await AddCasesAsync(db, OperatorId, 3, Now.AddDays(-1));

        (await SweepAsync(db)).Should().Be(1);
    }

    // ---- Unlock -------------------------------------------------------------------------------

    [Fact]
    public async Task OnlyAnAdministratorUnlocks_AndOnlyAfterEveryOverdueTransferIsSettled()
    {
        await using var db = await SeedAsync();
        var refunds = await AddCasesAsync(db, OperatorId, 3, Now.AddDays(-1));
        await SweepAsync(db);

        (await UnlockAsync(db, StaffId, UserRole.Staff)).ErrorCode.Should().Be(UserAdministrationErrorCodes.Forbidden);
        (await ModerateUnlockAsync(db, StaffId, UserRole.Staff)).ErrorCode.Should().Be(UserAccountErrors.Forbidden);

        var blocked = await UnlockAsync(db, AdministratorId, UserRole.Administrator);
        blocked.IsFailure.Should().BeTrue();
        blocked.ErrorMetadata!["outstandingAmountVnd"].Should().Be(30_000m);
        (await ModerateUnlockAsync(db, AdministratorId, UserRole.Administrator)).IsFailure.Should().BeTrue();

        foreach (var refund in refunds)
        {
            refund.MarkTransferReported(Now);
            refund.Complete(DirectRefundCase.MethodTravelerConfirmed, "1.0", Now);
        }
        await db.SaveChangesAsync();

        (await UnlockAsync(db, AdministratorId, UserRole.Administrator)).IsSuccess.Should().BeTrue();
        (await db.Users.FindAsync(OperatorId))!.Status.Should().Be(AccountStatus.Active);
        (await SweepAsync(db)).Should().Be(0, "the transfers before the unlock no longer count");
    }

    [Fact]
    public async Task AdministratorCannotReachAnOperatorThatIsNotLockedByTheOverdueRule()
    {
        await using var db = await SeedAsync();
        (await db.Users.FindAsync(OperatorId))!.Lock("Policy breach", Now, StaffId);
        await db.SaveChangesAsync();

        (await UnlockAsync(db, AdministratorId, UserRole.Administrator)).IsFailure.Should().BeTrue();
        (await UnlockAsync(db, StaffId, UserRole.Staff)).IsSuccess.Should().BeTrue();
    }

    // ---- Summary ------------------------------------------------------------------------------

    [Fact]
    public async Task Summary_ReportsOnlyTheSignedInOperatorsTransfers()
    {
        await using var db = await SeedAsync();
        await AddCasesAsync(db, OperatorId, 2, Now.AddDays(-1));
        await AddCaseAsync(db, OperatorId, Now.AddHours(5));
        await AddCasesAsync(db, OtherOperatorId, 1, Now.AddDays(-1));

        var result = await SummaryAsync(db, OperatorId, nameof(UserRole.TourOperator));

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(new OverdueRefundTransferSummaryDto(2, 20_000, true, 2, 3, 90, Now.AddHours(5)));
    }

    [Fact]
    public async Task Summary_WithoutOverdueTransfers_ReportsNothingSuspended()
    {
        await using var db = await SeedAsync();

        var result = await SummaryAsync(db, OperatorId, nameof(UserRole.TourOperator));

        result.Value.Should().Be(new OverdueRefundTransferSummaryDto(0, 0, false, 0, 3, 90, null));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(StaffId, nameof(UserRole.Staff))]
    [InlineData(TravelerId, nameof(UserRole.Traveler))]
    public async Task Summary_RejectsOtherCallers(long? userId, string? role)
    {
        await using var db = await SeedAsync();

        (await SummaryAsync(db, userId, role)).ErrorCode.Should().Be(DirectRefundErrorCodes.AccessDenied);
    }

    // ---- Helpers ------------------------------------------------------------------------------

    private static async Task<TestDbContext> SeedAsync()
    {
        var db = TestDbContext.Create();
        await TourBookingTestData.SeedTravelerAsync(db, TravelerId);
        db.Users.AddRange(
            new User { Id = StaffId, Email = "staff@test.local", FullName = "Staff", Role = UserRole.Staff, Status = AccountStatus.Active },
            new User { Id = AdministratorId, Email = "admin@test.local", FullName = "Admin", Role = UserRole.Administrator, Status = AccountStatus.Active });
        foreach (var operatorId in new[] { OperatorId, OtherOperatorId })
        {
            var tour = TourBookingTestData.SeedBookableTour(operatorId, 1_000_000m);
            db.Tours.Add(tour);
            await db.SaveChangesAsync();
            db.TourSchedules.Add(TourBookingTestData.SeedSchedule(tour, Now.AddDays(20), 50, 0));
            await db.SaveChangesAsync();
        }
        return db;
    }

    private static DirectRefundCase AwaitingTransfer(long bookingId, DateTimeOffset recipientConfirmedAtUtc)
    {
        var refund = DirectRefundCase.Create(bookingId, DirectRefundCase.SourcePolicyCancellation, 10_000, 10_000, recipientConfirmedAtUtc);
        refund.ConfirmRecipient("VCB", "1234", "Traveler", recipientConfirmedAtUtc);
        return refund;
    }

    private static Task<long> ScheduleIdAsync(TestDbContext db, long operatorId) =>
        db.TourSchedules.Where(schedule => schedule.Tour.OperatorUserId == operatorId).Select(schedule => schedule.Id).SingleAsync();

    private static async Task<DirectRefundCase> AddCaseAsync(TestDbContext db, long operatorId, DateTimeOffset deadline)
    {
        var booking = Booking.Create(99, await ScheduleIdAsync(db, operatorId), 1, 10_000, BookingStatus.Confirmed, PaymentStatus.Paid);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        var refund = AwaitingTransfer(booking.Id, deadline - DirectRefundCase.TransferWindow);
        db.DirectRefundCases.Add(refund);
        await db.SaveChangesAsync();
        return refund;
    }

    private static async Task<List<DirectRefundCase>> AddCasesAsync(TestDbContext db, long operatorId, int count, DateTimeOffset deadline)
    {
        var refunds = new List<DirectRefundCase>();
        for (var index = 0; index < count; index++) refunds.Add(await AddCaseAsync(db, operatorId, deadline));
        return refunds;
    }

    private static FakeDateTimeProvider Clock => new() { UtcNow = Now };

    private static FakeCurrentUserService Caller(long? id, string? role) => new() { UserId = id, Role = role };

    private static Task<int> SweepAsync(TestDbContext db, OverdueTransferLockOptions? options = null) =>
        new OverdueRefundTransferLockProcessor(db, Clock, options ?? Options, new NoOpUserUnlockLock()).LockOverdueOperatorsAsync(default);

    private static async Task<Application.Common.Models.Result<QuoteTourBookingResponse>> QuoteAsync(TestDbContext db, long operatorId) =>
        await new QuoteTourBookingQueryHandler(db, Caller(TravelerId, nameof(UserRole.Traveler)), Clock)
            .Handle(new((await ScheduleIdAsync(db, operatorId)).ToString(), new(1, 0, 0), null), default);

    private static async Task<Application.Common.Models.Result<CreateTourBookingResponse>> CreateAsync(TestDbContext db, long operatorId)
    {
        var options = new TourBookingOptions { PaymentExpiry = TimeSpan.FromMinutes(15), MaxUnpaidBookingsPerTraveler = 3 };
        return await new CreateTourBookingCommandHandler(db, Caller(TravelerId, nameof(UserRole.Traveler)), Clock,
                new PendingBookingExpiryProcessor(db, Clock, options), options, new FakePiiProtector())
            .Handle(new((await ScheduleIdAsync(db, operatorId)).ToString(),
                [new("Nguyen Van A", ParticipantType.Adult, null, null, null, null, null)], null, Guid.NewGuid()), default);
    }

    private static Task<Application.Common.Models.Result<UnlockUserAccountResponse>> UnlockAsync(TestDbContext db, long actorId, UserRole role) =>
        new UnlockUserAccountCommandHandler(db, Caller(actorId, role.ToString()), Clock, new NoOpUserUnlockLock())
            .Handle(new(OperatorId, "All transfers settled", Guid.NewGuid().ToString("N")), default);

    private static Task<Application.Common.Models.Result<UserAccountDto>> ModerateUnlockAsync(TestDbContext db, long actorId, UserRole role) =>
        new ModerateUserAccountCommandHandler(db, Caller(actorId, role.ToString()), Clock, new NoOpFailureRecorder(), new NoOpUserUnlockLock())
            .Handle(new(OperatorId, false, "All transfers settled"), default);

    private static Task<Application.Common.Models.Result<OverdueRefundTransferSummaryDto>> SummaryAsync(TestDbContext db, long? userId, string? role) =>
        new GetOverdueRefundTransferSummaryQueryHandler(db, Caller(userId, role), Clock, Options).Handle(new(), default);

    private sealed class NoOpFailureRecorder : IAuditFailureRecorder
    {
        public Task RecordAsync(AuditFailureEvent auditEvent) => Task.CompletedTask;
    }

    private sealed class NoOpUserUnlockLock : IUserUnlockLock
    {
        public Task AcquireAsync(long administratorUserId, string idempotencyKey, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AcquireTargetUserAsync(long targetUserId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}