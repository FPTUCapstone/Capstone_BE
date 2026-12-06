using System.Globalization;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Bookings.DirectRefunds.Common;

/// <summary>Builds durable Notification rows for the direct-refund lifecycle (spec §8).</summary>
public static class DirectRefundNotifications
{
    public static Notification TransferReported(long travelerUserId, long caseId, DateTimeOffset deadlineAtUtc, DateTimeOffset nowUtc) =>
        new()
        {
            UserId = travelerUserId,
            Channel = NotificationChannel.Push,
            Type = "DirectRefundTransferReported",
            Title = "Đã có thông báo chuyển tiền hoàn",
            Body = string.Create(CultureInfo.InvariantCulture,
                $"Đơn vị tổ chức tour đã báo chuyển khoản hoàn tiền trực tiếp. Vui lòng xác nhận đã nhận tiền trước {deadlineAtUtc.ToOffset(TimeSpan.FromHours(7)):HH:mm 'ngày' dd/MM/yyyy} (giờ Việt Nam)."),
            RelatedEntityType = "DirectRefundCase",
            RelatedEntityId = caseId,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = nowUtc,
        };

    public static Notification CaseCompleted(long recipientUserId, long caseId, string method, DateTimeOffset nowUtc) =>
        new()
        {
            UserId = recipientUserId,
            Channel = NotificationChannel.Push,
            Type = "DirectRefundCaseCompleted",
            Title = "Hoàn tiền trực tiếp đã hoàn tất",
            Body = method == DirectRefundCase.MethodAutoCompletedAfter72Hours
                ? "Yêu cầu hoàn tiền trực tiếp đã tự động hoàn tất sau thời hạn xác nhận 72 giờ."
                : method == DirectRefundCase.MethodAdminResolved
                    ? "Quản trị viên đã giải quyết yêu cầu hoàn tiền trực tiếp này."
                    : "Khoản chuyển tiền hoàn trực tiếp đã được xác nhận.",
            RelatedEntityType = "DirectRefundCase",
            RelatedEntityId = caseId,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = nowUtc,
        };

    public static Notification TransferDeadlineOverdue(long operatorUserId, long caseId, DateTimeOffset nowUtc) =>
        new()
        {
            UserId = operatorUserId,
            Channel = NotificationChannel.Push,
            Type = "DirectRefundTransferOverdue",
            Title = "Quá hạn chuyển tiền hoàn trực tiếp",
            Body = "Bạn chưa gửi bằng chứng chuyển tiền trong thời hạn 72 giờ. Vui lòng xử lý ngay.",
            RelatedEntityType = "DirectRefundCase",
            RelatedEntityId = caseId,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = nowUtc,
        };
}