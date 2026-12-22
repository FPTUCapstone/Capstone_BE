using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Traveler.PostTripComplaints.Escalate;
using TripMate.Application.Features.Traveler.PostTripComplaints.GetContext;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Traveler.PostTripComplaints.Escalate;

public sealed class EscalateRejectedComplaintTests
{
    private const long OperatorId = 2;
    private const long TravelerId = 3;
    private const long StaffId = 9;
    private const long BookingId = 10;
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Escalate_AfterOperatorRejection_MovesToStaffReviewAndNotifiesParties()
    {
        await using var db = TestDbContext.Create();
        var complaint = await SeedRejectedComplaintAsync(db);
        var contextBefore = await new GetPostTripComplaintContextQueryHandler(
            db, Caller(TravelerId), Clock).Handle(new(BookingId), default);
        contextBefore.Value.Complaint!.CanEscalateToStaff.Should().BeTrue();
        contextBefore.Value.Complaint.RejectionReason.Should().Be("Không đủ căn cứ");

        var result = await new EscalateRejectedComplaintCommandHandler(db, Caller(TravelerId), Clock)
            .Handle(new(complaint.Id, "Có ảnh và tin nhắn chứng minh sự cố."), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(nameof(PostTripComplaintStatus.AwaitingStaffReview));
        (await db.PostTripComplaints.SingleAsync(c => c.Id == complaint.Id)).Status
            .Should().Be(PostTripComplaintStatus.AwaitingStaffReview);
        (await db.Notifications.Select(n => n.UserId).ToListAsync())
            .Should().BeEquivalentTo([TravelerId, OperatorId, StaffId]);
        (await db.AuditLogs.AnyAsync(a => a.ActionType == EscalateRejectedComplaintCommandHandler.AuditAction
            && a.AffectedEntityId == complaint.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task Escalate_AfterStaffDecision_IsRejected()
    {
        await using var db = TestDbContext.Create();
        var complaint = await SeedRejectedComplaintAsync(db);
        db.ComplaintStaffReviewEvents.Add(ComplaintStaffReviewEvent.Create(
            complaint.Id, StaffId, Guid.NewGuid(), new string('A', 64), ComplaintStaffReviewEvent.Reject,
            "Đã đối chiếu bằng chứng", "Điều khoản", null, null, Now));
        await db.SaveChangesAsync();

        var context = await new GetPostTripComplaintContextQueryHandler(
            db, Caller(TravelerId), Clock).Handle(new(BookingId), default);
        context.Value.Complaint!.CanEscalateToStaff.Should().BeFalse();

        var result = await new EscalateRejectedComplaintCommandHandler(db, Caller(TravelerId), Clock)
            .Handle(new(complaint.Id, "Muốn khiếu nại lại"), default);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(EscalateComplaintErrorCodes.NotEligible);
    }

    [Fact]
    public async Task Escalate_RejectsOtherTravelerAndBlankReason()
    {
        await using var db = TestDbContext.Create();
        var complaint = await SeedRejectedComplaintAsync(db);

        var blank = await new EscalateRejectedComplaintCommandHandler(db, Caller(TravelerId), Clock)
            .Handle(new(complaint.Id, "   "), default);
        blank.ErrorCode.Should().Be(EscalateComplaintErrorCodes.InvalidReason);

        var other = await new EscalateRejectedComplaintCommandHandler(db, Caller(999), Clock)
            .Handle(new(complaint.Id, "Lý do hợp lệ"), default);
        other.ErrorCode.Should().Be(EscalateComplaintErrorCodes.Forbidden);
    }

    private static async Task<PostTripComplaint> SeedRejectedComplaintAsync(TestDbContext db)
    {
        var tour = (Tour)Activator.CreateInstance(typeof(Tour), nonPublic: true)!;
        typeof(Tour).GetProperty(nameof(Tour.Id))!.SetValue(tour, 1L);
        typeof(Tour).GetProperty(nameof(Tour.OperatorUserId))!.SetValue(tour, OperatorId);
        typeof(Tour).GetProperty(nameof(Tour.Title))!.SetValue(tour, "Tour Hội An");
        var schedule = TourSchedule.Create(Now.AddDays(-5), Now.AddDays(-4), "Hội An", 20, Now.AddDays(-10));
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Id))!.SetValue(schedule, 5L);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.TourId))!.SetValue(schedule, 1L);
        typeof(TourSchedule).GetProperty(nameof(TourSchedule.Tour))!.SetValue(schedule, tour);
        var booking = Booking.Restore(BookingId, TravelerId, schedule.Id, 1, 500_000m, BookingStatus.Completed,
            PaymentStatus.Paid, Booking.DefaultCancellationPolicySnapshot);
        var complaint = PostTripComplaint.Create(BookingId, TravelerId, PostTripComplaintReasonCategory.ServiceQuality,
            "Hướng dẫn viên đến trễ", Now.AddDays(-3), Now.AddDays(4), 500_000m);
        complaint.Reject(OperatorId, "Không đủ căn cứ", Now.AddDays(-1));
        db.Users.Add(new User { Id = StaffId, Email = "staff@test.local", FullName = "Staff", Role = UserRole.Staff, Status = AccountStatus.Active });
        db.Tours.Add(tour);
        db.TourSchedules.Add(schedule);
        db.Bookings.Add(booking);
        db.PostTripComplaints.Add(complaint);
        await db.SaveChangesAsync();
        return complaint;
    }

    private static FakeCurrentUserService Caller(long id) => new() { UserId = id, Role = nameof(UserRole.Traveler) };
    private static FakeDateTimeProvider Clock => new() { UtcNow = Now };
}
