using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Operator.PostTripComplaints.Deadlines;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Operator.PostTripComplaints.Deadlines;

/// <summary>Audit 2026-12-02 bug #11: the expiry notice was English and never reached the Tour Operator.</summary>
public sealed class OperatorComplaintDeadlineProcessorTests
{
    private const long OperatorId = 2;
    private const long TravelerId = 3;
    private const long BookingId = 10;
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task UnansweredComplaint_EscalatesToStaffAndNotifiesPartiesInVietnamese()
    {
        await using var db = TestDbContext.Create();
        SeedBooking(db);
        db.Users.Add(new User { Id = 99, Email = "staff@test.local", FullName = "Staff", Role = UserRole.Staff, Status = AccountStatus.Active });
        var complaint = PostTripComplaint.Create(BookingId, TravelerId, PostTripComplaintReasonCategory.Other,
            "Details", Now.AddDays(-4), Now.AddDays(-1), 7000m);
        db.PostTripComplaints.Add(complaint);
        await db.SaveChangesAsync();

        int escalated = await Processor(db).ExpireOverdueAsync(CancellationToken.None);

        escalated.Should().Be(1);
        (await db.PostTripComplaints.SingleAsync(c => c.Id == complaint.Id)).Status
            .Should().Be(PostTripComplaintStatus.AwaitingStaffReview);
        var notifications = await db.Notifications.OrderBy(n => n.UserId).ToListAsync();
        notifications.Select(n => n.UserId).Should().Equal(OperatorId, TravelerId, 99);
        notifications.Should().OnlyContain(n => n.Type == OperatorComplaintDeadlineProcessor.EscalatedNotificationType
            && n.RelatedEntityId == complaint.Id);
        notifications[0].Title.Should().Be("Khiếu nại đã quá hạn phản hồi — chuyển TripMate xem xét");
        notifications[0].Body.Should().Be(
            $"Bạn đã không phản hồi khiếu nại #{complaint.Id} trước hạn chót. Khiếu nại đã được chuyển sang nhân viên TripMate xem xét.");
        notifications[1].Body.Should().Be(
            "Đơn vị tổ chức tour không phản hồi khiếu nại trước hạn chót. Khiếu nại đã được chuyển sang nhân viên TripMate xem xét.");
        notifications[2].Title.Should().Be($"Khiếu nại #{complaint.Id} cần xem xét");
    }

    [Fact]
    public async Task UnansweredReconsideration_EscalatesToStaffAndNotifiesPartiesInVietnamese()
    {
        await using var db = TestDbContext.Create();
        SeedBooking(db);
        db.Users.Add(new User { Id = 99, Email = "staff@test.local", FullName = "Staff", Role = UserRole.Staff, Status = AccountStatus.Active });
        var complaint = PostTripComplaint.Create(BookingId, TravelerId, PostTripComplaintReasonCategory.Other,
            "Details", Now.AddDays(-10), Now.AddDays(-7), 7000m);
        complaint.ProposePartialRefund(OperatorId, 2500m, "Evidence supports this amount.", Now.AddDays(-9),
            Now.AddDays(-6));
        complaint.CounterPartialRefund(TravelerId, 4000m, "Too low.", Now.AddDays(-8), Now.AddDays(-1));
        db.PostTripComplaints.Add(complaint);
        await db.SaveChangesAsync();

        int escalated = await Processor(db).ExpireOverdueAsync(CancellationToken.None);

        escalated.Should().Be(1);
        (await db.PostTripComplaints.SingleAsync(c => c.Id == complaint.Id)).Status
            .Should().Be(PostTripComplaintStatus.AwaitingStaffReview);
        var notifications = await db.Notifications.OrderBy(n => n.UserId).ToListAsync();
        notifications.Select(n => n.UserId).Should().Equal(OperatorId, TravelerId, 99);
        notifications[0].Title.Should().Be("Đã quá hạn gửi đề xuất cuối cùng — chuyển TripMate xem xét");
        notifications[0].Body.Should().Be(
            $"Bạn đã không gửi lại đề xuất hoàn tiền một phần cho khiếu nại #{complaint.Id} trước hạn chót. Khiếu nại đã được chuyển sang nhân viên TripMate xem xét.");
        notifications[1].Body.Should().Be(
            "Đơn vị tổ chức tour không gửi lại đề xuất hoàn tiền một phần trước hạn chót. Khiếu nại đã được chuyển sang nhân viên TripMate xem xét.");
    }

    private static OperatorComplaintDeadlineProcessor Processor(TestDbContext db) =>
        new(db, new FakeDateTimeProvider { UtcNow = Now }, new OperatorComplaintDeadlineOptions());

    private static void SeedBooking(TestDbContext db)
    {
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        typeof(Tour).GetProperty(nameof(Tour.Id))!.SetValue(tour, 1L);
        typeof(Tour).GetProperty(nameof(Tour.OperatorUserId))!.SetValue(tour, OperatorId);
        var schedule = TourSchedule.Create(Now.AddDays(-12), Now.AddDays(-11), "Da Nang", 20, Now.AddDays(-20));
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Id))!.SetValue(schedule, 5L);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.TourId))!.SetValue(schedule, 1L);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Tour))!.SetValue(schedule, tour);
        var booking = Booking.Restore(BookingId, TravelerId, schedule.Id, 1, 7000m, BookingStatus.Completed,
            PaymentStatus.Paid, Booking.DefaultCancellationPolicySnapshot);
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Bookings.Add(booking);
    }
}