using FluentAssertions;

using TripMate.Application.Features.Bookings.DirectRefunds.Common;

using Xunit;

namespace TripMate.Application.UnitTests.Features.Bookings.DirectRefunds;

public sealed class DirectRefundNotificationsTests
{
    [Fact]
    public void TransferReportedShowsTheDeadlineInVietnamTime()
    {
        var deadlineAtUtc = new DateTimeOffset(2026, 12, 31, 20, 5, 0, TimeSpan.Zero);

        var notification = DirectRefundNotifications.TransferReported(42, 7, deadlineAtUtc, deadlineAtUtc.AddHours(-72));

        notification.Body.Should().Be(
            "Đơn vị tổ chức tour đã báo chuyển khoản hoàn tiền trực tiếp. "
            + "Vui lòng xác nhận đã nhận tiền trước 03:05 ngày 01/01/2027 (giờ Việt Nam).");
    }
}