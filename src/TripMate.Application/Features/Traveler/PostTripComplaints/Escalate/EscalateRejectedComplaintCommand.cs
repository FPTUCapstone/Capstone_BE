using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.PostTripComplaints.Escalate;

public static class EscalateComplaintErrorCodes
{
    public const string Unauthorized = "complaint.unauthorized";
    public const string Forbidden = "complaint.forbidden";
    public const string NotFound = "complaint.not_found";
    public const string InvalidReason = "complaint.invalid_escalation_reason";
    public const string NotEligible = "complaint.escalation_not_eligible";
}

public sealed record EscalateRejectedComplaintResponse(long ComplaintId, string Status);

public sealed record EscalateRejectedComplaintCommand(long ComplaintId, string? Reason)
    : IRequest<Result<EscalateRejectedComplaintResponse>>;

/// <summary>
/// UC-67/UC-81: allows the owning Traveler to appeal a straight Tour Operator rejection
/// to Staff/Admin review while preserving the single-complaint-per-booking invariant.
/// Complaints already decided by Staff/Admin cannot be re-escalated via this endpoint.
/// </summary>
public sealed class EscalateRejectedComplaintCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock)
    : IRequestHandler<EscalateRejectedComplaintCommand, Result<EscalateRejectedComplaintResponse>>
{
    public const string AuditAction = "PostTripComplaintEscalatedByTraveler";
    public const string NotificationType = "PostTripComplaintEscalatedToStaff";

    public async Task<Result<EscalateRejectedComplaintResponse>> Handle(
        EscalateRejectedComplaintCommand request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler))
            return Result.Failure<EscalateRejectedComplaintResponse>(
                EscalateComplaintErrorCodes.Unauthorized, "Traveler access is required.");

        string trimmedReason = request.Reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason) || trimmedReason.Length > PostTripComplaint.RejectionReasonMaxLength)
            return Result.Failure<EscalateRejectedComplaintResponse>(
                EscalateComplaintErrorCodes.InvalidReason,
                $"Escalation reason is required and must be at most {PostTripComplaint.RejectionReasonMaxLength} characters.");

        if (request.ComplaintId <= 0)
            return Result.Failure<EscalateRejectedComplaintResponse>(
                EscalateComplaintErrorCodes.NotFound, "Complaint not found.");

        DateTimeOffset now = clock.UtcNow;
        return await dbContext.ExecuteInSerializableTransactionAsync(async token =>
        {
            PostTripComplaint? complaint = await dbContext.PostTripComplaints
                .SingleOrDefaultAsync(c => c.Id == request.ComplaintId, token);
            if (complaint is null)
                return Result.Failure<EscalateRejectedComplaintResponse>(
                    EscalateComplaintErrorCodes.NotFound, "Complaint not found.");

            if (complaint.TravelerUserId != travelerId)
                return Result.Failure<EscalateRejectedComplaintResponse>(
                    EscalateComplaintErrorCodes.Forbidden, "This complaint belongs to another account.");

            bool staffDecided = await dbContext.ComplaintStaffReviewEvents.AsNoTracking()
                .AnyAsync(e => e.ComplaintId == complaint.Id
                    && (e.Action == ComplaintStaffReviewEvent.Reject
                        || e.Action == ComplaintStaffReviewEvent.RefundFull
                        || e.Action == ComplaintStaffReviewEvent.RefundPartial),
                    token);
            if (staffDecided
                || complaint.Status != PostTripComplaintStatus.Rejected
                || complaint.ResponseAction != PostTripComplaintResponseAction.Reject)
            {
                return Result.Failure<EscalateRejectedComplaintResponse>(
                    EscalateComplaintErrorCodes.NotEligible,
                    "Only a complaint rejected directly by the tour operator can be escalated to TripMate review.");
            }

            complaint.EscalateRejectedByTraveler(travelerId, trimmedReason);

            dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
                travelerId, AuditAction, Notification.PostTripComplaintRelatedEntityType,
                complaint.Id, now, AuditOutcome.Success, trimmedReason));

            dbContext.Notifications.Add(Notice(complaint, travelerId,
                "Đã gửi yêu cầu TripMate phân xử",
                $"Yêu cầu xem xét lại khiếu nại #{complaint.Id} đã được chuyển tới nhân viên TripMate.", now));

            long? operatorUserId = await dbContext.Bookings.AsNoTracking()
                .Where(b => b.Id == complaint.BookingId)
                .Select(b => (long?)b.TourSchedule.Tour.OperatorUserId)
                .SingleOrDefaultAsync(token);
            if (operatorUserId is long operatorId)
            {
                dbContext.Notifications.Add(Notice(complaint, operatorId,
                    $"Khiếu nại #{complaint.Id} được yêu cầu phân xử",
                    "Khách hàng không đồng ý với quyết định từ chối và đã yêu cầu nhân viên TripMate xem xét lại.", now));
            }

            List<long> staffIds = await dbContext.Users.AsNoTracking()
                .Where(u => u.Role == UserRole.Staff && u.Status == AccountStatus.Active)
                .Select(u => u.Id)
                .ToListAsync(token);
            foreach (long staffId in staffIds)
            {
                dbContext.Notifications.Add(Notice(complaint, staffId,
                    $"Khiếu nại #{complaint.Id} cần phân xử",
                    "Khách hàng đã yêu cầu xem xét lại sau khi đơn vị tổ chức tour từ chối khiếu nại.", now));
            }

            await dbContext.SaveChangesAsync(token);
            return Result.Success(new EscalateRejectedComplaintResponse(complaint.Id, complaint.Status.ToString()));
        }, cancellationToken);
    }

    private static Notification Notice(PostTripComplaint complaint, long userId, string title, string body,
        DateTimeOffset now) => new()
        {
            UserId = userId,
            Channel = NotificationChannel.Push,
            Type = NotificationType,
            Title = title,
            Body = body,
            RelatedEntityType = Notification.PostTripComplaintRelatedEntityType,
            RelatedEntityId = complaint.Id,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = now,
        };
}
