using System.Reflection;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Bookings.Cancel;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.Features.Bookings.Preview;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Bookings.Cancel;

// BR-158: a Traveler may cancel one or more participants of a group booking; BR-135 applies to the
// PaidAmount of the cancelled participants only; the rest of the booking is unchanged.
public sealed class PartialCancellationTests
{
    private static readonly DateTimeOffset Departure = new(2026, 12, 30, 1, 0, 0, TimeSpan.Zero);

    private sealed record Seeded(Booking Booking, long[] ParticipantIds);

    // 2 adults × 1,000,000 + 1 child × 500,000 = 2,500,000, voucher -250,000 => paid 2,250,000.
    private static async Task<Seeded> SeedAsync(TestDbContext db, bool fullyPaid = true)
    {
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        Set(tour, nameof(Tour.Id), 21L);
        Set(tour, nameof(Tour.OperatorUserId), 8L);
        Set(tour, nameof(Tour.Title), "Huế 2N1Đ");
        Set(tour, nameof(Tour.BasePrice), 1_000_000m);
        Set(tour, nameof(Tour.Status), TourStatus.Approved);
        var schedule = (TourSchedule)Activator.CreateInstance(typeof(TourSchedule), nonPublic: true)!;
        Set(schedule, nameof(TourSchedule.Id), 31L);
        Set(schedule, nameof(TourSchedule.TourId), 21L);
        Set(schedule, nameof(TourSchedule.Tour), tour);
        Set(schedule, nameof(TourSchedule.StartAtUtc), Departure);
        Set(schedule, nameof(TourSchedule.EndAtUtc), Departure.AddDays(1));
        Set(schedule, nameof(TourSchedule.TotalCapacity), 10);
        Set(schedule, nameof(TourSchedule.ReservedCapacity), 3);
        Set(schedule, nameof(TourSchedule.AdultPrice), 1_000_000m);
        Set(schedule, nameof(TourSchedule.ChildPrice), 500_000m);
        Set(schedule, nameof(TourSchedule.Status), TourScheduleStatus.Scheduled);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Users.Add(new User { Id = 7, Email = "traveler@test.local", FullName = "Traveler", Role = UserRole.Traveler });
        await db.SaveChangesAsync();

        var participants = new[]
        {
            BookingParticipant.Create("Nguyễn An", ParticipantType.Adult, null, null, null, null, null),
            BookingParticipant.Create("Trần Bình", ParticipantType.Adult, null, null, null, null, null),
            BookingParticipant.Create("Nguyễn Cúc", ParticipantType.Child, null, null, null, null, null),
        };
        participants[0].SetListPrice(1_000_000m);
        participants[1].SetListPrice(1_000_000m);
        participants[2].SetListPrice(500_000m);
        var booking = Booking.Create("BK-20261201-00001", 7, 31, null, 1_000_000m, 250_000m, 2_250_000m,
            participants, Departure.AddDays(-30), Departure.AddDays(-29));
        if (fullyPaid)
            booking.MarkPaid(Departure.AddDays(-30).AddMinutes(5));
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        if (fullyPaid)
        {
            db.PaymentTransactions.Add(Payment(51, booking.Id, 2_250_000m, Departure.AddDays(-30)));
            await db.SaveChangesAsync();
        }

        return new Seeded(booking, booking.Participants.Select(p => p.Id).OrderBy(id => id).ToArray());
    }

    private static CancelBookingCommandHandler Handler(TestDbContext db, DateTimeOffset now,
        string role = nameof(UserRole.Traveler), long userId = 7) =>
        new(db, new FakeCurrentUserService { UserId = userId, Role = role },
            new FakeDateTimeProvider { UtcNow = now }, new NoConflict());

    [Fact]
    public void Shares_SpreadPaidAmountByListPrice_IncludingVoucherDiscount()
    {
        var participants = new[]
        {
            BookingParticipant.Create("A", ParticipantType.Adult, null, null, null, null, null),
            BookingParticipant.Create("B", ParticipantType.Child, null, null, null, null, null),
        };
        Set(participants[0], nameof(BookingParticipant.Id), 1L);
        Set(participants[1], nameof(BookingParticipant.Id), 2L);
        participants[0].SetListPrice(1_000_000m);
        participants[1].SetListPrice(500_000m);
        var booking = Booking.Create("BK-1", 7, 31, null, 1_000_000m, 150_000m, 1_350_000m,
            participants, Departure.AddDays(-30), Departure.AddDays(-29));
        booking.MarkPaid(Departure.AddDays(-30));

        var shares = ParticipantPaidShares.Compute(booking, [1, 2]);

        shares[1].Should().Be(900_000m);
        shares[2].Should().Be(450_000m);
    }

    [Fact]
    public async Task CancelOneAdult_TwentyDaysOut_Refunds100PercentOfHisShare_AndKeepsTheBooking()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);
        var now = Departure.AddDays(-20);

        var result = await Handler(db, now).Handle(new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(),
            "ChangeOfPlans", "Ốm", ParticipantIds: [seeded.ParticipantIds[1]]), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(nameof(BookingStatus.Confirmed));
        result.Value.RefundAmount.Should().Be(900_000m); // 2,250,000 × 1,000,000 / 2,500,000
        result.Value.RemainingQuantity.Should().Be(2);
        result.Value.CancelledParticipantIds.Should().Equal(seeded.ParticipantIds[1]);

        db.ClearTrackedEntities();
        var booking = await db.Bookings.Include(b => b.Participants).SingleAsync();
        booking.Status.Should().Be(BookingStatus.Confirmed);
        booking.PaymentStatus.Should().Be(PaymentStatus.Paid);
        booking.Quantity.Should().Be(2);
        booking.Participants.Single(p => p.Id == seeded.ParticipantIds[1]).CancelledPaidShare.Should().Be(900_000m);
        (await db.TourSchedules.SingleAsync()).ReservedCapacity.Should().Be(2);
        (await db.Refunds.SingleAsync()).Amount.Should().Be(900_000m);
        db.RevokedTicketQrBookingIds.Should().BeEmpty("the remaining travellers keep their ticket");
        (await db.AuditLogs.SingleAsync()).ActionType.Should().Be(AuditActionTypes.BookingParticipantsCancelled);
        (await db.Notifications.CountAsync(n => n.Type == Notification.BookingParticipantsCancelledType))
            .Should().Be(2, "both the Traveler and the operator are told");
    }

    [Fact]
    public async Task CancelChild_TwelveDaysOut_Refunds50PercentOfHerShare()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);

        var result = await Handler(db, Departure.AddDays(-12)).Handle(new CancelBookingCommand(seeded.Booking.Id,
            Guid.NewGuid(), null, null, ParticipantIds: [seeded.ParticipantIds[2]]), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.RefundAmount.Should().Be(225_000m); // 450,000 × 50%
    }

    [Fact]
    public async Task UnderTenDays_RequiresConfirmation_ThenCancelsWithoutRefund()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);
        var now = Departure.AddDays(-5);

        var first = await Handler(db, now).Handle(new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(),
            null, null, ParticipantIds: [seeded.ParticipantIds[0]]), CancellationToken.None);
        first.ErrorCode.Should().Be(BookingCancellationErrorCodes.ConfirmationRequired);

        var confirmed = await Handler(db, now).Handle(new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(),
            null, null, Confirmed: true, ParticipantIds: [seeded.ParticipantIds[0]]), CancellationToken.None);
        confirmed.IsSuccess.Should().BeTrue(confirmed.ErrorMessage);
        confirmed.Value.RefundAmount.Should().Be(0m);
        (await db.Refunds.CountAsync()).Should().Be(0);
        (await db.TourSchedules.SingleAsync()).ReservedCapacity.Should().Be(2, "the seat still goes back on sale");
    }

    [Fact]
    public async Task SameKeyReplay_ReturnsTheSameResultWithoutCancellingTwice()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);
        var command = new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(), null, null,
            ParticipantIds: [seeded.ParticipantIds[1]]);

        var first = await Handler(db, Departure.AddDays(-20)).Handle(command, CancellationToken.None);
        db.ClearTrackedEntities();
        var replay = await Handler(db, Departure.AddDays(-20)).Handle(command, CancellationToken.None);

        replay.IsSuccess.Should().BeTrue(replay.ErrorMessage);
        replay.Value.RefundAmount.Should().Be(first.Value.RefundAmount);
        replay.Value.Status.Should().Be(nameof(BookingStatus.Confirmed));
        replay.Value.CancelledParticipantIds.Should().Equal(seeded.ParticipantIds[1]);
        (await db.Refunds.CountAsync()).Should().Be(1);
        (await db.Bookings.SingleAsync()).Quantity.Should().Be(2);
    }

    [Fact]
    public async Task FullCancellationAfterPartial_RefundsOnlyTheRemainingShare()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);
        var now = Departure.AddDays(-20);
        (await Handler(db, now).Handle(new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(), null, null,
            ParticipantIds: [seeded.ParticipantIds[1]]), CancellationToken.None)).IsSuccess.Should().BeTrue();
        db.ClearTrackedEntities();

        var full = await Handler(db, now).Handle(new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(),
            null, null), CancellationToken.None);

        full.IsSuccess.Should().BeTrue(full.ErrorMessage);
        full.Value.RefundAmount.Should().Be(1_350_000m, "2,250,000 paid − 900,000 already released");
        (await db.Refunds.SumAsync(r => r.Amount)).Should().Be(2_250_000m, "never more than what was paid");
        (await db.TourSchedules.SingleAsync()).ReservedCapacity.Should().Be(0);
    }

    [Fact]
    public async Task SelectingEveryone_IsRejected_InFavourOfFullCancellation()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);

        var result = await Handler(db, Departure.AddDays(-20)).Handle(new CancelBookingCommand(seeded.Booking.Id,
            Guid.NewGuid(), null, null, ParticipantIds: seeded.ParticipantIds), CancellationToken.None);

        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.PartialCoversAllParticipants);
        (await db.Bookings.SingleAsync()).Quantity.Should().Be(3);
    }

    [Fact]
    public async Task UnknownOrAlreadyCancelledParticipant_IsRejected()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);
        var now = Departure.AddDays(-20);
        await Handler(db, now).Handle(new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(), null, null,
            ParticipantIds: [seeded.ParticipantIds[1]]), CancellationToken.None);
        db.ClearTrackedEntities();

        var again = await Handler(db, now).Handle(new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(),
            null, null, ParticipantIds: [seeded.ParticipantIds[1]]), CancellationToken.None);
        var unknown = await Handler(db, now).Handle(new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(),
            null, null, ParticipantIds: [9999]), CancellationToken.None);

        again.ErrorCode.Should().Be(BookingCancellationErrorCodes.PartialParticipantInvalid);
        unknown.ErrorCode.Should().Be(BookingCancellationErrorCodes.PartialParticipantInvalid);
    }

    [Fact]
    public async Task UnpaidBooking_CannotBePartlyCancelled()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db, fullyPaid: false);

        var result = await Handler(db, Departure.AddDays(-29).AddHours(-12)).Handle(new CancelBookingCommand(
            seeded.Booking.Id, Guid.NewGuid(), null, null, ParticipantIds: [seeded.ParticipantIds[0]]),
            CancellationToken.None);

        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.PartialUnavailable);
    }

    [Fact]
    public async Task Operator_CannotCancelIndividualParticipants()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);

        var result = await Handler(db, Departure.AddDays(-20), nameof(UserRole.TourOperator), 8).Handle(
            new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(), "Ops", "x",
                ParticipantIds: [seeded.ParticipantIds[0]]), CancellationToken.None);

        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.Forbidden);
    }

    [Fact]
    public async Task CancellingBothAdults_WouldLeaveTheChildAlone_AndIsRejected()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);

        var result = await Handler(db, Departure.AddDays(-20)).Handle(new CancelBookingCommand(seeded.Booking.Id,
            Guid.NewGuid(), null, null, ParticipantIds: [seeded.ParticipantIds[0], seeded.ParticipantIds[1]]),
            CancellationToken.None);

        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.PartialLeavesNoAdult);
        (await db.Bookings.SingleAsync()).Quantity.Should().Be(3);
    }

    [Fact]
    public async Task CheckedInParticipant_CannotBeCancelled()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);
        db.BookingParticipantCheckIns.Add(BookingParticipantCheckIn.Create(
            seeded.ParticipantIds[1], seeded.Booking.Id, 1, 8, Departure.AddHours(-1)));
        await db.SaveChangesAsync();

        var result = await Handler(db, Departure.AddDays(-20)).Handle(new CancelBookingCommand(seeded.Booking.Id,
            Guid.NewGuid(), null, null, ParticipantIds: [seeded.ParticipantIds[1]]), CancellationToken.None);

        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.PartialParticipantInvalid);
    }

    [Fact]
    public async Task AfterDepartureStarted_TravelerCannotCancel_EvenWithConfirmation()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);

        var full = await Handler(db, Departure.AddMinutes(5)).Handle(new CancelBookingCommand(seeded.Booking.Id,
            Guid.NewGuid(), null, null, Confirmed: true), CancellationToken.None);
        var partial = await Handler(db, Departure.AddMinutes(5)).Handle(new CancelBookingCommand(seeded.Booking.Id,
            Guid.NewGuid(), null, null, Confirmed: true, ParticipantIds: [seeded.ParticipantIds[1]]), CancellationToken.None);

        full.ErrorCode.Should().Be(BookingCancellationErrorCodes.WindowClosed);
        partial.ErrorCode.Should().Be(BookingCancellationErrorCodes.WindowClosed);
        (await db.Bookings.SingleAsync()).Status.Should().Be(BookingStatus.Confirmed);
    }

    [Fact]
    public async Task PartlyCancelledBooking_StaysUpcomingInTripHistory_WithItsRefundVisible()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);
        var now = Departure.AddDays(-20);
        (await Handler(db, now).Handle(new CancelBookingCommand(seeded.Booking.Id, Guid.NewGuid(), null, null,
            ParticipantIds: [seeded.ParticipantIds[1]]), CancellationToken.None)).IsSuccess.Should().BeTrue();
        db.ClearTrackedEntities();
        var clock = new FakeDateTimeProvider { UtcNow = now };

        var upcoming = await new TripMate.Application.Features.TripHistory.List.ListTravelerTripsQueryHandler(db, clock)
            .Handle(new TripMate.Application.Features.TripHistory.List.ListTravelerTripsQuery(
                7, "Upcoming", null, null, null, 1, 20), CancellationToken.None);
        var cancelled = await new TripMate.Application.Features.TripHistory.List.ListTravelerTripsQueryHandler(db, clock)
            .Handle(new TripMate.Application.Features.TripHistory.List.ListTravelerTripsQuery(
                7, "Cancelled", null, null, null, 1, 20), CancellationToken.None);
        var detail = await new TripMate.Application.Features.TripHistory.Get.GetTravelerTripQueryHandler(db, clock)
            .Handle(new(7, TripMate.Application.Features.TripHistory.Common.TripRecordKinds.CommerceBooking,
                seeded.Booking.Id), CancellationToken.None);

        upcoming.IsSuccess.Should().BeTrue(upcoming.ErrorMessage);
        var card = upcoming.Value.Items.Should().ContainSingle().Subject;
        card.Status.Should().Be(nameof(BookingStatus.Confirmed));
        cancelled.Value.Items.Should().BeEmpty();
        detail.Value!.Refund.Should().NotBeNull("the Traveler still sees the partial refund");
        detail.Value.Participants.Adult.Should().Be(1);
        detail.Value.Participants.Child.Should().Be(1);
    }

    [Fact]
    public async Task Preview_ListsParticipantsAndEstimatesThePartialRefund()
    {
        await using var db = TestDbContext.Create();
        var seeded = await SeedAsync(db);
        var handler = new GetBookingCancellationPreviewQueryHandler(db,
            new FakeCurrentUserService { UserId = 7, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Departure.AddDays(-12) });

        var full = await handler.Handle(new GetBookingCancellationPreviewQuery(seeded.Booking.Id), CancellationToken.None);
        var partial = await handler.Handle(new GetBookingCancellationPreviewQuery(seeded.Booking.Id,
            [seeded.ParticipantIds[0]]), CancellationToken.None);

        full.Value.PartialCancellationAvailable.Should().BeTrue();
        full.Value.Participants.Should().HaveCount(3);
        full.Value.Scope.Should().Be("Full");
        full.Value.EstimatedRefundAmount.Should().Be(1_125_000m);
        partial.Value.Scope.Should().Be("Partial");
        partial.Value.RefundBaseAmount.Should().Be(900_000m);
        partial.Value.RefundPercent.Should().Be(50m);
        partial.Value.EstimatedRefundAmount.Should().Be(450_000m);
    }

    private static PaymentTransaction Payment(long id, long bookingId, decimal amount, DateTimeOffset at)
    {
        var transaction = (PaymentTransaction)Activator.CreateInstance(typeof(PaymentTransaction), nonPublic: true)!;
        Set(transaction, nameof(PaymentTransaction.Id), id);
        Set(transaction, nameof(PaymentTransaction.BookingId), bookingId);
        Set(transaction, nameof(PaymentTransaction.Amount), amount);
        Set(transaction, nameof(PaymentTransaction.TransactionType), PaymentTransaction.TypePayment);
        Set(transaction, nameof(PaymentTransaction.Status), PaymentTransactionStatus.Success);
        Set(transaction, nameof(PaymentTransaction.CreatedAtUtc), at);
        Set(transaction, nameof(PaymentTransaction.SucceededAtUtc), at);
        return transaction;
    }

    private sealed class NoConflict : IBookingCancellationPersistenceErrorClassifier
    {
        public bool IsIdempotencyKeyConflict(DbUpdateException exception) => false;
    }

    private static void Set<T>(object instance, string property, T value) => instance.GetType()
        .GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
        .SetValue(instance, value);
}
