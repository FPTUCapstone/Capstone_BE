using System.Reflection;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Bookings.Cancel;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Bookings.Cancel;

public sealed class CancelBookingCommandHandlerTests
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Handle_CouponSlotReleaseDependsOnPaymentAndReplayDoesNotReleaseTwice(
        bool paid, int expectedUsedCount)
    {
        await using var db = TestDbContext.Create();
        var now = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, now.AddDays(14), reservedCapacity: 1);
        var voucher = Voucher.Create(8, "SAVE10", VoucherDiscountType.Percentage, 10m,
            100_000m, 0m, 5, 1, now.AddDays(-2), now.AddDays(2), [tour], now.AddDays(-3));
        voucher.IncrementUsage();
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Vouchers.Add(voucher);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        await db.SaveChangesAsync();

        var booking = Booking.Create("BK-20261101-00001", 7, schedule.Id, voucher.Id,
            1_000m, 100m, 900m,
            [BookingParticipant.Create("Traveler", ParticipantType.Adult, null, null, null, null, null)],
            now.AddDays(-1), now.AddDays(1));
        if (paid) booking.MarkPaid(now.AddHours(-1));
        db.Bookings.Add(booking);
        db.VoucherRedemptions.Add(VoucherRedemption.Create(voucher, booking, 100m, now.AddDays(-1)));
        await db.SaveChangesAsync();
        if (paid)
        {
            db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, now.AddHours(-1)));
            await db.SaveChangesAsync();
        }

        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = now }, new NoIdempotencyConflict());
        var command = new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null);

        (await handler.Handle(command, CancellationToken.None)).IsSuccess.Should().BeTrue();
        (await handler.Handle(command, CancellationToken.None)).IsSuccess.Should().BeTrue();

        db.ClearTrackedEntities();
        (await db.Vouchers.SingleAsync()).UsedCount.Should().Be(expectedUsedCount);
        (await db.Bookings.SingleAsync()).DiscountAmount.Should().Be(100m);
        (await db.VoucherRedemptions.CountAsync()).Should().Be(1);
        (await db.BookingCancellationOperations.CountAsync()).Should().Be(1);
    }

    // BR-135 v3 (owner decision 11/11/2026): >14 days 100%; 10-14 days 50%; under 10 days 0%.
    [Theory]
    [InlineData(20, 100)]
    [InlineData(12, 50)]
    [InlineData(7, 0)]
    public async Task Handle_NewBookingPersistsPolicySnapshotAndAppliesItsTier(int daysBeforeDeparture,
        decimal expectedPercent)
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 1);
        var booking = Booking.Create(7, schedule.Id, 1, 1_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Bookings.Add(booking);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        await db.SaveChangesAsync();
        // Paid well before every tested "now" below (and more than 24h ahead of it), so the
        // 24h-since-payment full-refund rule never interferes with the BR-135 v3 tier being tested.
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, departure.AddDays(-25)));
        await db.SaveChangesAsync();
        db.ClearTrackedEntities();

        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = departure.AddDays(-daysBeforeDeparture) }, new NoIdempotencyConflict());

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null, Confirmed: expectedPercent == 0m),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RefundAmount.Should().Be(1_000m * expectedPercent / 100m);
        (await db.Bookings.SingleAsync()).CancellationPolicySnapshot
            .Should().Be(Booking.DefaultCancellationPolicySnapshot);
    }

    [Fact]
    public async Task Handle_TravelerCancellationTwelveDaysBeforeDeparture_CancelsAndCreatesPendingRefund()
    {
        // BR-135 v3: 10-14 days before departure = 50%.
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 2);
        var booking = Booking.Restore(41, 7, schedule.Id, 2, 800_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Bookings.Add(booking);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, departure.AddDays(-20)));
        await db.SaveChangesAsync();
        var clock = new FakeDateTimeProvider { UtcNow = departure.AddDays(-12) };
        var command = new CancelBookingCommand(booking.Id, Guid.NewGuid(), "ChangeOfPlans", "Cannot travel");
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) }, clock, new NoIdempotencyConflict());

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RefundAmount.Should().Be(400_000m);
        (await db.Bookings.SingleAsync()).Status.Should().Be(BookingStatus.Cancelled);
        (await db.Refunds.SingleAsync()).Should().BeEquivalentTo(new
        {
            BookingId = booking.Id,
            Amount = 400_000m,
            Status = RefundStatus.Pending,
            InitiatedBy = RefundInitiator.System,
        });
        (await db.TourSchedules.SingleAsync()).ReservedCapacity.Should().Be(0);
        db.RevokedTicketQrBookingIds.Should().ContainSingle().Which.Should().Be(booking.Id);
        (await db.AuditLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_SameIdempotencyKey_ReplaysExistingCancellationWithoutSecondRefund()
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 1);
        var booking = Booking.Restore(41, 7, schedule.Id, 1, 500_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour); db.TourSchedules.Add(schedule); db.Bookings.Add(booking);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, departure.AddDays(-10)));
        await db.SaveChangesAsync();
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = departure.AddDays(-20) }, new NoIdempotencyConflict()); // BR-135 v3: >14 days = 100%, a non-zero refund.
        var command = new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null);

        var first = await handler.Handle(command, CancellationToken.None);
        var replay = await handler.Handle(command, CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        replay.Should().BeEquivalentTo(first);
        (await db.Refunds.CountAsync()).Should().Be(1);
        (await db.BookingCancellationOperations.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_ConfirmedBookingWithoutVerifiedPayment_StillCancelsButCreatesNoRefund()
    {
        // UC-41 6.a1 (SRS 3.8.4.2): no verified successful payment exists — the cancellation
        // proceeds (not rolled back), no RefundRequest is created, MSG136.
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 1);
        var booking = Booking.Restore(41, 7, schedule.Id, 1, 500_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour); db.TourSchedules.Add(schedule); db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = departure.AddDays(-20) }, new NoIdempotencyConflict()); // BR-135 v3: >14 days = 100%, a non-zero refund is actually at stake here.

        var result = await handler.Handle(new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RefundAmount.Should().Be(0m);
        result.Value.RefundStatus.Should().Be("NotRequired");
        (await db.Bookings.SingleAsync()).Status.Should().Be(BookingStatus.Cancelled);
        (await db.Refunds.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_PaymentAmountMismatch_StillCancelsAndCreatesReconciliationRefund_AndNotifiesAdministrators()
    {
        // UC-41 6.b1 (SRS 3.8.4.2): a successful payment exists but its amount does not match the
        // booking's paid amount — the cancellation proceeds, a Reconciliation refund is created
        // and escalated to the Administrator, MSG136.
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 1);
        var booking = Booking.Restore(41, 7, schedule.Id, 1, 500_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour); db.TourSchedules.Add(schedule); db.Bookings.Add(booking);
        var admin = new User { Id = 99, Email = "admin@test.local", FullName = "Admin", Role = UserRole.Administrator, Status = AccountStatus.Active };
        db.Users.Add(admin);
        // A successful payment exists, but its amount (400_000) does not match the booking's
        // total amount (500_000) — FindSuccessfulPaymentAsync's amount-matched lookup finds
        // nothing, but FindAnySuccessfulPaymentAsync does.
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, 400_000m, departure.AddDays(-25)));
        await db.SaveChangesAsync();
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = departure.AddDays(-20) }, new NoIdempotencyConflict());

        var result = await handler.Handle(new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RefundStatus.Should().Be(nameof(RefundStatus.Reconciliation));
        (await db.Bookings.SingleAsync()).Status.Should().Be(BookingStatus.Cancelled);
        var refund = await db.Refunds.SingleAsync();
        refund.Status.Should().Be(RefundStatus.Reconciliation);
        refund.TransactionId.Should().Be(51);
        (await db.Notifications.CountAsync(n => n.UserId == admin.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Handle_TourOperatorWithoutReason_ReturnsReasonRequired()
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 1);
        var booking = Booking.Restore(41, 7, schedule.Id, 1, 500_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour); db.TourSchedules.Add(schedule); db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 8, Role = nameof(UserRole.TourOperator) },
            new FakeDateTimeProvider { UtcNow = departure.AddDays(-7) }, new NoIdempotencyConflict());

        var result = await handler.Handle(new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null),
            CancellationToken.None);

        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.ReasonRequired);
        (await db.Bookings.SingleAsync()).Status.Should().Be(BookingStatus.Confirmed);
    }

    [Fact]
    public async Task Handle_DeadlockVictim_RetriesBoundedlyAndReturnsTheDurableReplay()
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 1);
        var booking = Booking.Restore(41, 7, schedule.Id, 1, 500_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour); db.TourSchedules.Add(schedule); db.Bookings.Add(booking);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, departure.AddDays(-20)));
        await db.SaveChangesAsync();
        db.SerializableTransactionCompletionFailureFactory = attempt =>
            attempt == 1 ? new SimulatedDeadlockException() : null;
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = departure.AddDays(-12) }, new NoIdempotencyConflict()); // BR-135 v3: 10-14 days = 50%, a non-zero refund.

        var result = await handler.Handle(new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        db.TransactionExecutionCount.Should().Be(2);
        (await db.BookingCancellationOperations.CountAsync()).Should().Be(1);
        (await db.Refunds.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Handle_WhenDeadlocksExhaustBoundedRetries_ReturnsRetryableFailure()
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 1);
        var booking = Booking.Restore(41, 7, schedule.Id, 1, 500_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour); db.TourSchedules.Add(schedule); db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        db.SerializableTransactionCompletionFailureFactory = _ => new SimulatedDeadlockException();

        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = departure.AddDays(-7) }, new NoIdempotencyConflict());

        var result = await handler.Handle(new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.ConcurrentRetryExhausted);
        db.TransactionExecutionCount.Should().Be(3);
    }

    [Fact]
    public async Task Handle_TourOperatorCancelsBooking_CreatesInAppNotificationForTraveler()
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 1);
        var booking = Booking.Restore(41, 7, schedule.Id, 1, 500_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour); db.TourSchedules.Add(schedule); db.Bookings.Add(booking);
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, departure.AddDays(-20)));
        await db.SaveChangesAsync();

        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 8, Role = nameof(UserRole.TourOperator) },
            new FakeDateTimeProvider { UtcNow = departure.AddDays(-7) }, new NoIdempotencyConflict());

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id, Guid.NewGuid(), "Weather", "Bão lớn tại Đà Nẵng", Confirmed: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var notice = await db.Notifications.SingleAsync(n =>
            n.UserId == booking.TravelerUserId && n.Channel == NotificationChannel.InApp);
        notice.Type.Should().Be("BookingCancelledByOperator");
        notice.RelatedEntityType.Should().Be(Notification.BookingRelatedEntityType);
        notice.RelatedEntityId.Should().Be(booking.Id);
        notice.Body.Should().Contain("Bão lớn tại Đà Nẵng");
    }

    [Fact]
    public async Task Handle_TravelerCancelsBooking_CreatesInAppNotificationForOperator()
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 1);
        var booking = Booking.Restore(41, 7, schedule.Id, 1, 500_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour); db.TourSchedules.Add(schedule); db.Bookings.Add(booking);
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, departure.AddDays(-20)));
        await db.SaveChangesAsync();

        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = departure.AddDays(-12) }, new NoIdempotencyConflict());

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, "Đổi kế hoạch cá nhân", Confirmed: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var notice = await db.Notifications.SingleAsync(n =>
            n.UserId == tour.OperatorUserId && n.Channel == NotificationChannel.InApp);
        notice.Type.Should().Be("BookingCancelledByTraveler");
        notice.RelatedEntityType.Should().Be(Notification.BookingRelatedEntityType);
        notice.RelatedEntityId.Should().Be(booking.Id);
    }

    private static Tour CreateTour(long id, long operatorUserId)
    {
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        Set(tour, nameof(Tour.Id), id);
        Set(tour, nameof(Tour.OperatorUserId), operatorUserId);
        Set(tour, nameof(Tour.Title), "Test tour");
        Set(tour, nameof(Tour.BasePrice), 100m);
        Set(tour, nameof(Tour.DurationDays), 1);
        Set(tour, nameof(Tour.Status), TourStatus.Approved);
        return tour;
    }

    private static TourSchedule CreateSchedule(long id, Tour tour, DateTimeOffset departure, int reservedCapacity)
    {
        var schedule = (TourSchedule)Activator.CreateInstance(typeof(TourSchedule), nonPublic: true)!;
        Set(schedule, nameof(TourSchedule.Id), id);
        Set(schedule, nameof(TourSchedule.TourId), tour.Id);
        Set(schedule, nameof(TourSchedule.Tour), tour);
        Set(schedule, nameof(TourSchedule.StartAtUtc), departure);
        Set(schedule, nameof(TourSchedule.EndAtUtc), departure.AddHours(8));
        Set(schedule, nameof(TourSchedule.TotalCapacity), 10);
        Set(schedule, nameof(TourSchedule.ReservedCapacity), reservedCapacity);
        Set(schedule, nameof(TourSchedule.Status), TourScheduleStatus.Scheduled);
        return schedule;
    }

    [Fact]
    public void Handler_DoesNotDependOnPaymentOrRefundGateways()
    {
        var gatewayTypes = new[]
        {
            typeof(TripMate.Application.Features.Traveler.Payments.Common.IPaymentGateway),
            typeof(TripMate.Application.Features.Traveler.Payments.Common.IRefundPaymentGatewayResolver),
        };

        var parameterTypes = typeof(CancelBookingCommandHandler).GetConstructors()
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType);

        parameterTypes.Should().NotIntersectWith(gatewayTypes);
    }

    [Fact]
    public async Task Handle_TravelerCancelWithinTwentyFourHoursOfPayment_NoLongerBypassesTheRefundTier()
    {
        // BR-157 retired 11/11/2026: a recent payment no longer grants a full refund regardless
        // of the BR-135 tier. Paid 2 hours ago, but 24h before departure is still inside the
        // under-10-days 0% tier — only the tier (days before departure) decides the amount now.
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var now = departure.AddHours(-24);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 2);
        var booking = Booking.Restore(41, 7, schedule.Id, 2, 800_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Bookings.Add(booking);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, now.AddHours(-2)));
        await db.SaveChangesAsync();
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = now }, new NoIdempotencyConflict());

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null, Confirmed: true), // 0% tier needs MSG170 confirmation
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RefundAmount.Should().Be(0m);
        (await db.Refunds.CountAsync()).Should().Be(0, "a 0% refund creates no RefundRequest");
    }

    [Fact]
    public async Task Handle_TravelerCancelMoreThanTwentyFourHoursAfterPaymentStillRequiresConfirmation()
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var now = departure.AddHours(-24);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 2);
        var booking = Booking.Restore(41, 7, schedule.Id, 2, 800_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Bookings.Add(booking);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, now.AddHours(-25)));
        await db.SaveChangesAsync();
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = now }, new NoIdempotencyConflict());

        var result = await handler.Handle(new CancelBookingCommand(booking.Id, Guid.NewGuid(), null, null),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.ConfirmationRequired);
    }

    [Fact]
    public async Task Handle_TravelerCancelInsideSeventyTwoHoursWithoutConfirmation_RequiresConfirmation()
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 2);
        var booking = Booking.Restore(41, 7, schedule.Id, 2, 800_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Bookings.Add(booking);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, departure.AddDays(-10)));
        await db.SaveChangesAsync();
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = departure.AddHours(-24) }, new NoIdempotencyConflict());

        var result = await handler.Handle(new CancelBookingCommand(booking.Id, Guid.NewGuid(), "ChangeOfPlans", "Cannot travel"),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.ConfirmationRequired);
        (await db.Bookings.SingleAsync()).Status.Should().Be(BookingStatus.Confirmed);
        (await db.BookingCancellationOperations.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Handle_TravelerCancelInsideSeventyTwoHoursWithConfirmation_CancelsWithZeroRefund()
    {
        await using var db = TestDbContext.Create();
        var departure = new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);
        var tour = CreateTour(21, 8);
        var schedule = CreateSchedule(31, tour, departure, reservedCapacity: 2);
        var booking = Booking.Restore(41, 7, schedule.Id, 2, 800_000m, BookingStatus.Confirmed,
            PaymentStatus.Paid, TravelerCancellationPolicy.DefaultSnapshot);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Bookings.Add(booking);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        db.PaymentTransactions.Add(CreateSuccessfulPayment(51, booking.Id, booking.TotalAmount, departure.AddDays(-10)));
        await db.SaveChangesAsync();
        var handler = new CancelBookingCommandHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = departure.AddHours(-24) }, new NoIdempotencyConflict());

        var result = await handler.Handle(
            new CancelBookingCommand(booking.Id, Guid.NewGuid(), "ChangeOfPlans", "Cannot travel", Confirmed: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RefundAmount.Should().Be(0m);
        (await db.Bookings.SingleAsync()).Status.Should().Be(BookingStatus.Cancelled);
        (await db.Refunds.CountAsync()).Should().Be(0);
    }

    private static PaymentTransaction CreateSuccessfulPayment(long id, long bookingId, decimal amount,
        DateTimeOffset createdAtUtc)
    {
        var transaction = (PaymentTransaction)Activator.CreateInstance(typeof(PaymentTransaction), nonPublic: true)!;
        Set(transaction, nameof(PaymentTransaction.Id), id);
        Set(transaction, nameof(PaymentTransaction.BookingId), bookingId);
        Set(transaction, nameof(PaymentTransaction.Amount), amount);
        Set(transaction, nameof(PaymentTransaction.TransactionType), PaymentTransaction.TypePayment);
        Set(transaction, nameof(PaymentTransaction.Status), PaymentTransactionStatus.Success);
        Set(transaction, nameof(PaymentTransaction.CreatedAtUtc), createdAtUtc);
        Set(transaction, nameof(PaymentTransaction.SucceededAtUtc), createdAtUtc);
        return transaction;
    }

    private sealed class NoIdempotencyConflict : IBookingCancellationPersistenceErrorClassifier
    {
        public bool IsIdempotencyKeyConflict(Microsoft.EntityFrameworkCore.DbUpdateException exception) => false;
    }

    private static void Set<T>(object instance, string property, T value) => instance.GetType()
        .GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
        .SetValue(instance, value);
}