using System.Globalization;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Complaints.PartialRefundProposals;

/// <summary>MSG166–MSG168 (UC-75 decision record G3).</summary>
internal static class PartialRefundProposalNotifications
{
    private const string Title = "Đề xuất hoàn tiền một phần";

    public static Notification Accepted(PartialRefundProposal proposal, DateTimeOffset nowUtc) =>
        Create(proposal.TourOperatorUserId, Notification.PartialRefundProposalAcceptedType, proposal, nowUtc,
            string.Create(CultureInfo.GetCultureInfo("vi-VN"),
                $"Du khách đã chấp nhận đề xuất hoàn tiền một phần {proposal.ProposedAmount:N0} VNĐ của bạn cho đơn đặt tour {proposal.BookingCode}. Vui lòng xác nhận yêu cầu hoàn tiền."));

    public static Notification Declined(PartialRefundProposal proposal, DateTimeOffset nowUtc) =>
        Create(proposal.TourOperatorUserId, Notification.PartialRefundProposalDeclinedType, proposal, nowUtc,
            $"Du khách đã từ chối đề xuất hoàn tiền một phần của bạn cho đơn đặt tour {proposal.BookingCode}. Khiếu nại sẽ được xử lý theo hợp đồng hợp tác.");

    public static Notification CounterOffered(PartialRefundProposal proposal, decimal requestedAmount, DateTimeOffset nowUtc) =>
        Create(proposal.TourOperatorUserId, "PartialRefundCounterOffer", proposal, nowUtc,
            string.Create(CultureInfo.GetCultureInfo("vi-VN"),
                $"Du khách đề nghị mức hoàn {requestedAmount:N0} VNĐ cho đơn đặt tour {proposal.BookingCode}. Vui lòng xem xét và gửi đề xuất điều chỉnh cuối cùng trong vòng 3 ngày."));

    public static IEnumerable<Notification> AcceptedUnderStaffReview(PartialRefundProposal proposal,
        DateTimeOffset nowUtc)
    {
        string body = $"Du khách đã chấp nhận đề xuất hoàn tiền một phần cho đơn đặt tour {proposal.BookingCode}, nhưng hệ thống không thể tự động tạo khoản hoàn tiền. Nhân viên TripMate sẽ xem xét khiếu nại và quyết định hoàn tiền.";
        yield return Create(proposal.TravelerUserId, Notification.PartialRefundAcceptanceUnderStaffReviewType,
            proposal, nowUtc, body);
        yield return Create(proposal.TourOperatorUserId, Notification.PartialRefundAcceptanceUnderStaffReviewType,
            proposal, nowUtc, body);
    }

    public static IEnumerable<Notification> Expired(PartialRefundProposal proposal, DateTimeOffset nowUtc)
    {
        string body = $"Đề xuất hoàn tiền một phần cho đơn đặt tour {proposal.BookingCode} không được phản hồi trong 3 ngày nên đã đóng như bị từ chối. Khiếu nại sẽ được xử lý theo hợp đồng hợp tác.";
        yield return Create(proposal.TravelerUserId, Notification.PartialRefundProposalExpiredType, proposal, nowUtc, body);
        yield return Create(proposal.TourOperatorUserId, Notification.PartialRefundProposalExpiredType, proposal, nowUtc, body);
    }

    private static Notification Create(long userId, string type, PartialRefundProposal proposal,
        DateTimeOffset nowUtc, string body) => new()
        {
            UserId = userId,
            Channel = NotificationChannel.Push,
            Type = type,
            Title = Title,
            Body = body,
            RelatedEntityType = Notification.PostTripComplaintRelatedEntityType,
            RelatedEntityId = proposal.ComplaintId,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = nowUtc,
        };
}