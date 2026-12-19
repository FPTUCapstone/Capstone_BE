using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;

namespace TripMate.Application.UnitTests.Features.Scheduling.Common;

/// <summary>
/// Pins the wording of messages that only a defensive branch can produce (no request reaches them in a test), so a
/// change of text is a deliberate edit (UC-10 QA 2026-12-18, BUG-10).
/// </summary>
public sealed class SchedulingMessagesTests
{
    [Fact]
    public void DefensiveMessages_AreVietnamese()
    {
        SchedulingMessages.NoVisitableDay.Should().Be("Không có địa điểm nào ghé được trong ngày này.");
        SchedulingMessages.ConstraintsCannotProduceItinerary
            .Should().Be("Với các ràng buộc đã chọn, chưa thể tạo lịch trình.");
    }
}
