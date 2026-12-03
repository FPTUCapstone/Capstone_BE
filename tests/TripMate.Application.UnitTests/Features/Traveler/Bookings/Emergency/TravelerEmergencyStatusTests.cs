using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Operator.Tours.Emergency;
using TripMate.Application.Features.Operator.Tours.Emergency.Common;
using TripMate.Application.Features.Traveler.Bookings.Emergency;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Traveler.Bookings.Emergency;

public sealed class TravelerEmergencyStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly FakePasswordHasher PasswordHasher = new();
    private const string ValidOperatorPassword = "OperatorPass123!";

    [Fact]
    public async Task Status_OwnerLoadsSensitiveInstructionsAndTickets()
    {
        await using var db = TestDbContext.Create();
        var schedule = SeedSchedule(db);
        var booking = SeedBooking(db, schedule);
        SeedTraveler(db, booking.TravelerUserId);
        schedule.ReserveCapacity(1);
        SeedSuccessfulPayment(db, booking);
        db.Tickets.AddRange(
            Ticket.Create(booking.Id, TicketStatus.Valid),
            Ticket.Create(booking.Id, TicketStatus.Used));
        await db.SaveChangesAsync();
        var currentUser = new FakeCurrentUserService
        {
            UserId = 2,
            Role = nameof(UserRole.TourOperator),
        };
        var clock = new FakeDateTimeProvider { UtcNow = Now };
        await StopScheduleAsync(db, schedule, currentUser, clock);
        currentUser.UserId = booking.TravelerUserId;
        currentUser.Role = nameof(UserRole.Traveler);

        var result = await new GetTourBookingEmergencyStatusQueryHandler(db, currentUser)
            .Handle(new GetTourBookingEmergencyStatusQuery(booking.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ImmediateInstructions.Should().Be(
            "Stay with the guide at the verified meeting point.");
        result.Value.EmergencyContact.Should().Be("0900000000");
        result.Value.ReasonCategory.Should().Be(nameof(EmergencyTourReason.SafetyIncident));
        result.Value.Action.Should().Be(EmergencyTourCancellationOperation.EmergencyStopActiveAction);
        result.Value.BookingStatus.Should().Be(nameof(BookingStatus.Interrupted));
        result.Value.TotalTicketCount.Should().Be(2);
        result.Value.CancelledTicketCount.Should().Be(1);
        result.Value.UsedTicketCount.Should().Be(1);
    }

    [Fact]
    public async Task Acknowledge_IsIdempotentAndDoesNotInferTravelerSafety()
    {
        await using var db = TestDbContext.Create();
        var schedule = SeedSchedule(db);
        var booking = SeedBooking(db, schedule);
        SeedTraveler(db, booking.TravelerUserId);
        schedule.ReserveCapacity(1);
        SeedSuccessfulPayment(db, booking);
        await db.SaveChangesAsync();
        var currentUser = new FakeCurrentUserService
        {
            UserId = 2,
            Role = nameof(UserRole.TourOperator),
        };
        var clock = new FakeDateTimeProvider { UtcNow = Now };
        await StopScheduleAsync(db, schedule, currentUser, clock);
        currentUser.UserId = booking.TravelerUserId;
        currentUser.Role = nameof(UserRole.Traveler);
        var handler = new AcknowledgeTourBookingEmergencyStatusCommandHandler(
            db, currentUser, clock);

        var first = await handler.Handle(
            new AcknowledgeTourBookingEmergencyStatusCommand(booking.Id),
            CancellationToken.None);
        clock.UtcNow = Now.AddMinutes(10);
        var replay = await handler.Handle(
            new AcknowledgeTourBookingEmergencyStatusCommand(booking.Id),
            CancellationToken.None);
        var status = await new GetTourBookingEmergencyStatusQueryHandler(db, currentUser)
            .Handle(new GetTourBookingEmergencyStatusQuery(booking.Id), CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        replay.IsSuccess.Should().BeTrue();
        first.Value.AcknowledgedAtUtc.Should().Be(Now);
        replay.Value.AcknowledgedAtUtc.Should().Be(Now);
        status.Value.AcknowledgedAtUtc.Should().Be(Now);
    }

    [Fact]
    public async Task Status_AfterAnEmergencyStopOfAPaidBooking_SaysTheRefundIsUnderReview()
    {
        await using var db = TestDbContext.Create();
        var schedule = SeedSchedule(db);
        var booking = SeedBooking(db, schedule);
        SeedTraveler(db, booking.TravelerUserId);
        schedule.ReserveCapacity(1);
        SeedSuccessfulPayment(db, booking);
        await db.SaveChangesAsync();
        var currentUser = new FakeCurrentUserService { UserId = 2, Role = nameof(UserRole.TourOperator) };
        var clock = new FakeDateTimeProvider { UtcNow = Now };
        await StopScheduleAsync(db, schedule, currentUser, clock);
        currentUser.UserId = booking.TravelerUserId;
        currentUser.Role = nameof(UserRole.Traveler);

        var result = await new GetTourBookingEmergencyStatusQueryHandler(db, currentUser)
            .Handle(new GetTourBookingEmergencyStatusQuery(booking.Id), CancellationToken.None);

        result.Value.RefundHandling.Should().Be(EmergencyRefundHandling.UnderReview);
    }

    [Theory]
    [InlineData(true, true, EmergencyRefundHandling.RefundSubmitted)]
    [InlineData(true, false, EmergencyRefundHandling.UnderReview)]
    [InlineData(false, false, EmergencyRefundHandling.NotApplicable)]
    public async Task Status_AfterACancellationBeforeDeparture_SaysHowTheRefundIsHandled(
        bool paid, bool verifiedPayment, string expected)
    {
        await using var db = TestDbContext.Create();
        var schedule = SeedSchedule(db, Now.AddDays(4));
        var booking = SeedBooking(db, schedule,
            paid ? BookingStatus.Confirmed : BookingStatus.PendingPayment,
            paid ? PaymentStatus.Paid : PaymentStatus.Unpaid);
        SeedTraveler(db, booking.TravelerUserId);
        schedule.ReserveCapacity(1);
        if (verifiedPayment)
            SeedSuccessfulPayment(db, booking);
        await db.SaveChangesAsync();
        var currentUser = new FakeCurrentUserService { UserId = 2, Role = nameof(UserRole.TourOperator) };
        var clock = new FakeDateTimeProvider { UtcNow = Now };
        var preview = await new GetEmergencyTourImpactQueryHandler(db, currentUser, clock)
            .Handle(new GetEmergencyTourImpactQuery(1, schedule.Id), CancellationToken.None);
        (await new EmergencyTourCommandHandler(db, currentUser, clock, PasswordHasher,
                new NoOpWeatherSafetyReviewNotifier())
            .Handle(new CancelBeforeDepartureCommand(1, schedule.Id, Guid.NewGuid(),
                preview.Value.ImpactVersion, EmergencyTourReason.WeatherEmergency,
                "Typhoon makes the departure unsafe."), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
        currentUser.UserId = booking.TravelerUserId;
        currentUser.Role = nameof(UserRole.Traveler);

        var result = await new GetTourBookingEmergencyStatusQueryHandler(db, currentUser)
            .Handle(new GetTourBookingEmergencyStatusQuery(booking.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RefundHandling.Should().Be(expected);
    }

    [Fact]
    public async Task Status_AfterCancellingAnOperatorDirectBooking_SaysTheRefundWasSubmitted()
    {
        // Audit 2026-12-02 bug #2: the OperatorDirect DirectRefundCase was invisible to the status query.
        await using var db = TestDbContext.Create();
        var (schedule, booking) = SeedPaidOperatorDirectBooking(db);
        await db.SaveChangesAsync();

        var action = await CancelBeforeDepartureAsync(db, schedule);
        var status = await StatusAsTravelerAsync(db, booking);

        action.Value.RefundsSubmitted.Should().Be(1);
        (await db.DirectRefundCases.CountAsync()).Should().Be(1);
        status.Value.RefundHandling.Should().Be(EmergencyRefundHandling.RefundSubmitted);
        status.Value.DirectRefund.Should().BeTrue("the Tour Operator refunds it, not the platform refund flow");
    }

    [Fact]
    public async Task CancelBeforeDeparture_WhenTheOperatorDirectBookingWasAlreadyRefunded_SendsItToReviewUncounted()
    {
        // An earlier direct refund already reserves the whole payment, so no emergency case can be created.
        await using var db = TestDbContext.Create();
        var (schedule, booking) = SeedPaidOperatorDirectBooking(db);
        db.DirectRefundCases.Add(DirectRefundCase.Create(booking.Id, DirectRefundCase.SourceToCancellation,
            100_000L, 100_000L, Now.AddDays(-1), null));
        await db.SaveChangesAsync();

        var action = await CancelBeforeDepartureAsync(db, schedule);
        var status = await StatusAsTravelerAsync(db, booking);

        action.Value.RefundsSubmitted.Should().Be(0);
        (await db.DirectRefundCases.CountAsync()).Should().Be(1);
        status.Value.RefundHandling.Should().Be(EmergencyRefundHandling.UnderReview);
    }

    private static (TourSchedule Schedule, Booking Booking) SeedPaidOperatorDirectBooking(TestDbContext db)
    {
        var schedule = SeedSchedule(db, Now.AddDays(4));
        var booking = SeedBooking(db, schedule);
        typeof(Booking).GetProperty(nameof(Booking.PaymentFlow))!.SetValue(booking, PaymentFlow.OperatorDirect);
        SeedTraveler(db, booking.TravelerUserId);
        schedule.ReserveCapacity(1);
        SeedSuccessfulPayment(db, booking);
        return (schedule, booking);
    }

    private static async Task<TripMate.Application.Common.Models.Result<EmergencyTourActionResponse>>
        CancelBeforeDepartureAsync(TestDbContext db, TourSchedule schedule)
    {
        var currentUser = new FakeCurrentUserService { UserId = 2, Role = nameof(UserRole.TourOperator) };
        var clock = new FakeDateTimeProvider { UtcNow = Now };
        var preview = await new GetEmergencyTourImpactQueryHandler(db, currentUser, clock)
            .Handle(new GetEmergencyTourImpactQuery(1, schedule.Id), CancellationToken.None);
        return await new EmergencyTourCommandHandler(db, currentUser, clock, PasswordHasher,
                new NoOpWeatherSafetyReviewNotifier())
            .Handle(new CancelBeforeDepartureCommand(1, schedule.Id, Guid.NewGuid(),
                preview.Value.ImpactVersion, EmergencyTourReason.TransportFailure,
                "The coach broke down before departure."), CancellationToken.None);
    }

    private static async Task<TripMate.Application.Common.Models.Result<TourBookingEmergencyStatusResponse>>
        StatusAsTravelerAsync(TestDbContext db, Booking booking)
    {
        var traveler = new FakeCurrentUserService
        {
            UserId = booking.TravelerUserId,
            Role = nameof(UserRole.Traveler),
        };
        return await new GetTourBookingEmergencyStatusQueryHandler(db, traveler)
            .Handle(new GetTourBookingEmergencyStatusQuery(booking.Id), CancellationToken.None);
    }

    private static async Task StopScheduleAsync(
        TestDbContext db,
        TourSchedule schedule,
        FakeCurrentUserService currentUser,
        FakeDateTimeProvider clock)
    {
        var preview = await new GetEmergencyTourImpactQueryHandler(db, currentUser, clock)
            .Handle(new GetEmergencyTourImpactQuery(1, schedule.Id), CancellationToken.None);
        await new EmergencyTourCommandHandler(db, currentUser, clock, PasswordHasher, new NoOpWeatherSafetyReviewNotifier())
            .Handle(new EmergencyStopActiveCommand(1, schedule.Id, Guid.NewGuid(),
                preview.Value.ImpactVersion, ValidOperatorPassword,
                EmergencyTourReason.SafetyIncident,
                "Road access is unsafe and the trip must stop.",
                "Stay with the guide at the verified meeting point.", "0900000000",
                "incident-123"), CancellationToken.None);
    }

    private static TourSchedule SeedSchedule(TestDbContext db) => SeedSchedule(db, Now.AddHours(-1));

    private static TourSchedule SeedSchedule(TestDbContext db, DateTimeOffset start)
    {
        SeedApprovedOperator(db);
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        typeof(Tour).GetProperty(nameof(Tour.Id))!.SetValue(tour, 1L);
        typeof(Tour).GetProperty(nameof(Tour.OperatorUserId))!.SetValue(tour, 2L);
        typeof(Tour).GetProperty(nameof(Tour.Status))!.SetValue(tour, TourStatus.Published);
        var schedule = TourSchedule.Create(
            start, start.AddHours(8), "Da Nang", 20, Now);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Id))!.SetValue(schedule, 5L);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.TourId))!.SetValue(schedule, 1L);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Tour))!.SetValue(schedule, tour);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        return schedule;
    }

    private static void SeedApprovedOperator(TestDbContext db)
    {
        var user = new User
        {
            Role = UserRole.TourOperator,
            Status = AccountStatus.Active,
            Email = "operator@example.test",
            FullName = "UC70 Operator",
            PasswordHash = PasswordHasher.Hash(ValidOperatorPassword),
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        };
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, 2L);
        db.Users.Add(user);
        db.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = 2,
            User = user,
            CompanyName = "UC70 Tours",
            TaxCode = "UC70-TAX",
            BusinessLicenseNo = "UC70-LICENSE",
            ApprovalStatus = OperatorApprovalStatus.Approved,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        });
    }

    private static void SeedTraveler(TestDbContext db, long userId)
    {
        var traveler = new User
        {
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            Email = $"traveler-{userId}@example.test",
            FullName = "UC70 Traveler",
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        };
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(traveler, userId);
        db.Users.Add(traveler);
    }

    private static Booking SeedBooking(TestDbContext db, TourSchedule schedule,
        BookingStatus status = BookingStatus.Confirmed, PaymentStatus paymentStatus = PaymentStatus.Paid)
    {
        var booking = Booking.Restore(10, 3, schedule.Id, 1, 100_000m,
            status, paymentStatus,
            Booking.DefaultCancellationPolicySnapshot);
        typeof(Booking).GetProperty(nameof(Booking.TourSchedule))!.SetValue(booking, schedule);
        db.Bookings.Add(booking);
        return booking;
    }

    private static void SeedSuccessfulPayment(TestDbContext db, Booking booking)
    {
        var payment = PaymentTransaction.Create(
            booking.Id, PaymentGateway.PayOS, 100_000m, 1234, Now);
        payment.MarkSuccess($"paid-{booking.Id}", null, Now, 0m);
        db.PaymentTransactions.Add(payment);
    }
}