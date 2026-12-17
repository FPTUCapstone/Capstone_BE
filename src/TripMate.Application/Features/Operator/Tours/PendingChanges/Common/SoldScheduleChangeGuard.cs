using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Operator.Tours.PendingChanges.Common;

/// <summary>
/// Protects Travelers who already hold seats on a departure. A draft version may not move the
/// departure or return time of a schedule that has sold or held slots — the Traveler planned
/// leave, transport and hotels around that date and never agreed to a new one. To move such a
/// departure the operator cancels it (100% refund, BR-136) and opens a new one. A meeting-point
/// change stays allowed; the affected Travelers are notified when the version is approved.
/// Applied at save, submit and approve, since bookings can arrive between those steps.
/// </summary>
public static class SoldScheduleChangeGuard
{
    public const string TimeLockedMessage =
        "Lịch khởi hành đã có khách đặt chỗ nên không thể đổi ngày/giờ khởi hành hoặc kết thúc. "
        + "Hãy hủy lịch này (khách được hoàn 100%) và thêm lịch khởi hành mới.";

    public static Result Validate(TourSchedule live, PendingChangeScheduleItem proposed)
    {
        if (live.ReservedCapacity > 0
            && (proposed.StartAtUtc.ToUniversalTime() != live.StartAtUtc.ToUniversalTime()
                || proposed.EndAtUtc.ToUniversalTime() != live.EndAtUtc.ToUniversalTime()))
        {
            return Result.Failure(OperatorTourErrorCodes.ScheduleTimeLockedBySoldSlots, TimeLockedMessage);
        }

        return Result.Success();
    }

    public static bool MeetingPointChanged(TourSchedule live, PendingChangeScheduleItem proposed) =>
        !string.Equals(Normalize(live.MeetingPoint), Normalize(proposed.MeetingPoint), StringComparison.Ordinal)
        || live.MeetingLatitude != proposed.MeetingLatitude
        || live.MeetingLongitude != proposed.MeetingLongitude;

    private static string Normalize(string? value) => value?.Trim() ?? string.Empty;
}
