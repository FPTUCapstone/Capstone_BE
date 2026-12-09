using System.Globalization;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.PreTripCheck;

/// <summary>
/// TM-234 spec §8: the evening notice, as an InApp row (inbox) and a Push row (delivered by the alert queue). The
/// text names no place, so it is safe on a lock screen; the stops are read from <c>pre-trip-check</c> after opening.
/// </summary>
public static class PreTripCheckNotifications
{
    public const string WarningTitle = "Lịch trình ngày mai cần xem lại";
    public const string InfoOnlyTitle = "Chuẩn bị cho lịch trình ngày mai";
    public const string TipSeparator = " · ";
    public const int MaxTipsInBody = 3;

    private const string WarningBodyFormat =
        "{0} điểm dừng có thể bị ảnh hưởng bởi thời tiết hoặc giờ mở cửa. Mở lịch trình để xem và đổi điểm.";

    /// <returns>The InApp row then the Push row, or nothing when the outcome sends no notice.</returns>
    public static IReadOnlyList<Notification> Create(long travelerUserId, PreTripCheckResult result, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(result);
        (string Title, string Body)? text = result.Outcome switch
        {
            PreTripCheckResult.WarningOutcome => (
                WarningTitle,
                string.Format(CultureInfo.InvariantCulture, WarningBodyFormat, result.Stops.Count)),
            PreTripCheckResult.InfoOnlyOutcome => (
                InfoOnlyTitle,
                string.Join(TipSeparator, result.Tips.Take(MaxTipsInBody).Select(tip => tip.Text))),
            _ => null,
        };
        if (text is not { } content)
        {
            return [];
        }

        return
        [
            Build(travelerUserId, result.ItineraryId, NotificationChannel.InApp, content, nowUtc),
            Build(travelerUserId, result.ItineraryId, NotificationChannel.Push, content, nowUtc),
        ];
    }

    private static Notification Build(
        long travelerUserId,
        long itineraryId,
        NotificationChannel channel,
        (string Title, string Body) content,
        DateTimeOffset nowUtc) =>
        new()
        {
            UserId = travelerUserId,
            Channel = channel,
            Type = Notification.PreTripCheckType,
            Title = content.Title,
            Body = content.Body,
            RelatedEntityType = Notification.ItineraryRelatedEntityType,
            RelatedEntityId = itineraryId,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = nowUtc.ToUniversalTime(),
        };
}