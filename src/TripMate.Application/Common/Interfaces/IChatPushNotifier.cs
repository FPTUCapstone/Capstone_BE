using System.Text.RegularExpressions;

using TripMate.Domain.Entities;

namespace TripMate.Application.Common.Interfaces;

public sealed record ChatPushNotificationPayload(
    string ConversationKind,
    long ConversationId,
    long MessageId,
    long SenderUserId,
    string SenderName,
    string ConversationTitle,
    string RawContent,
    IReadOnlyCollection<long> RecipientUserIds);

public interface IChatPushNotifier
{
    Task NotifyNewMessageAsync(ChatPushNotificationPayload payload, CancellationToken cancellationToken);
}

public static partial class ChatPushMessageFormatter
{
    public const string AndroidChannelId = "tripmate_chat_messages_v2";
    public const string PushType = "chat_message";
    public const int MaxPreviewLength = 120;

    [GeneratedRegex(@"^tripmate:itinerary-share:[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex ItineraryShareMarkerRegex();

    [GeneratedRegex(@"^tripmate:location-share:[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex LocationShareMarkerRegex();

    public static string FormatPreview(string? rawContent)
    {
        var trimmed = rawContent?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Đã gửi một tin nhắn mới";
        }

        if (ItineraryShareMarkerRegex().IsMatch(trimmed))
        {
            return "Đã chia sẻ một lịch trình";
        }

        if (LocationShareMarkerRegex().IsMatch(trimmed))
        {
            return "Đã chia sẻ vị trí trực tiếp";
        }

        if (trimmed.Length <= MaxPreviewLength)
        {
            return trimmed;
        }

        return string.Concat(trimmed.AsSpan(0, MaxPreviewLength - 1), "…");
    }

    public static (string Title, string Body) BuildTitleAndBody(ChatPushNotificationPayload payload)
    {
        var preview = FormatPreview(payload.RawContent);
        var sender = string.IsNullOrWhiteSpace(payload.SenderName) ? "TripMate" : payload.SenderName.Trim();
        if (string.Equals(payload.ConversationKind, ItineraryShare.Direct, StringComparison.Ordinal))
        {
            return (sender, preview);
        }

        var title = string.IsNullOrWhiteSpace(payload.ConversationTitle) ? sender : payload.ConversationTitle.Trim();
        return (title, $"{sender}: {preview}");
    }
}