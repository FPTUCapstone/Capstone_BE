using FluentAssertions;

using TripMate.Application.Features.Admin.Bookings.Common;
using TripMate.Application.Features.Admin.Bookings.GetDetail;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using Xunit;

namespace TripMate.Application.UnitTests.Features.Admin.Bookings;

public sealed class GetPlatformBookingDetailQueryHandlerTests
{
    [Fact]
    public async Task Handle_WhenStaffQueriesExistingBooking_ReturnsFullReadOnlyDetailWithTransactionsAndRefunds()
    {
        using var db = TestDbContext.Create();
        var now = DateTimeOffset.Parse("2026-12-01T08:00:00Z");

        var traveler = new User
        {
            Id = 10,
            FullName = "Nguyen Van A",
            Email = "traveler@test.com",
            PhoneNumber = "0901234567",
            PasswordHash = "hash",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
        };
        var operatorUser = new User
        {
            Id = 20,
            FullName = "Operator Owner",
            Email = "op@test.com",
            PhoneNumber = "0907654321",
            PasswordHash = "hash",
            Role = UserRole.TourOperator,
            Status = AccountStatus.Active,
        };
        var operatorProfile = new OperatorProfile
        {
            UserId = 20,
            CompanyName = "Central Vietnam Tours",
            CommissionRate = 10m,
        };
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        typeof(Tour).GetProperty(nameof(Tour.Id))!.SetValue(tour, 30L);
        typeof(Tour).GetProperty(nameof(Tour.OperatorUserId))!.SetValue(tour, 20L);
        typeof(Tour).GetProperty(nameof(Tour.OperatorProfile))!.SetValue(tour, operatorProfile);
        typeof(Tour).GetProperty(nameof(Tour.Title))!.SetValue(tour, "Da Nang Heritage Day Tour");
        typeof(Tour).GetProperty(nameof(Tour.Status))!.SetValue(tour, TourStatus.Published);

        var schedule = (TourSchedule)Activator.CreateInstance(typeof(TourSchedule), nonPublic: true)!;
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Id))!.SetValue(schedule, 40L);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.TourId))!.SetValue(schedule, 30L);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Tour))!.SetValue(schedule, tour);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.StartAtUtc))!.SetValue(schedule, now.AddDays(5));
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.EndAtUtc))!.SetValue(schedule, now.AddDays(5).AddHours(8));

        var participant = BookingParticipant.Create(
            "Nguyen Van A", ParticipantType.Adult, "0901234567", "traveler@test.com", null, null, null);
        var booking = Booking.Create(
            bookingCode: "TM-BK-1001",
            travelerUserId: 10,
            tourScheduleId: 40,
            voucherId: null,
            unitPrice: 1_000_000m,
            discountAmount: 200_000m,
            totalAmount: 1_800_000m,
            participants: [participant],
            bookedAtUtc: now,
            paymentExpiresAtUtc: now.AddMinutes(15));
        typeof(Booking).GetProperty(nameof(Booking.Id))!.SetValue(booking, 50L);
        typeof(Booking).GetProperty(nameof(Booking.TourSchedule))!.SetValue(booking, schedule);

        var tx = PaymentTransaction.Create(50L, PaymentGateway.PayOS, 1_800_000m, 123456, now);
        typeof(PaymentTransaction).GetProperty(nameof(PaymentTransaction.Id))!.SetValue(tx, 60L);
        var refund = Refund.CreateForLatePayment(50L, 60L, 1_800_000m, now.AddMinutes(20));
        typeof(Refund).GetProperty(nameof(Refund.Id))!.SetValue(refund, 70L);

        db.Users.AddRange(traveler, operatorUser);
        db.OperatorProfiles.Add(operatorProfile);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Bookings.Add(booking);
        db.PaymentTransactions.Add(tx);
        db.Refunds.Add(refund);
        await db.SaveChangesAsync();

        var staff = new FakeCurrentUserService { UserId = 99, Role = nameof(UserRole.Staff) };
        var handler = new GetPlatformBookingDetailQueryHandler(db, staff);

        var result = await handler.Handle(new GetPlatformBookingDetailQuery(50L), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.BookingCode.Should().Be("TM-BK-1001");
        result.Value.Traveler.FullName.Should().Be("Nguyen Van A");
        result.Value.Tour.Title.Should().Be("Da Nang Heritage Day Tour");
        result.Value.Tour.OperatorName.Should().Be("Central Vietnam Tours");
        result.Value.GrossAmount.Should().Be(2_000_000m);
        result.Value.Participants.Should().ContainSingle(p => p.FullName == "Nguyen Van A");
        result.Value.Transactions.Should().ContainSingle(t => t.TransactionId == 60L && t.Gateway == "PayOS");
        result.Value.Refunds.Should().ContainSingle(r => r.RefundId == 70L && r.Amount == 1_800_000m);
    }

    [Fact]
    public async Task Handle_WhenNotStaffOrMissingBooking_ReturnsExpectedFailure()
    {
        using var db = TestDbContext.Create();
        var admin = new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Administrator) };
        var forbidden = await new GetPlatformBookingDetailQueryHandler(db, admin)
            .Handle(new GetPlatformBookingDetailQuery(50L), CancellationToken.None);
        forbidden.IsFailure.Should().BeTrue();
        forbidden.ErrorCode.Should().Be(PlatformBookingErrorCodes.Forbidden);

        var staff = new FakeCurrentUserService { UserId = 2, Role = nameof(UserRole.Staff) };
        var notFound = await new GetPlatformBookingDetailQueryHandler(db, staff)
            .Handle(new GetPlatformBookingDetailQuery(999L), CancellationToken.None);
        notFound.IsFailure.Should().BeTrue();
        notFound.ErrorCode.Should().Be(PlatformBookingErrorCodes.NotFound);
    }
}
