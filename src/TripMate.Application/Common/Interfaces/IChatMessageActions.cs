namespace TripMate.Application.Common.Interfaces;

public sealed record ChatMessageContent(string Content, bool Recalled, bool Edited);

public interface IChatMessageActions
{
    ChatMessageContent Read(string kind, long conversationId, long messageId, string content);
}

public static class ChatMessagePresentation
{
    public const string Direct = "direct-conversations";
    public const string ChatGroup = "chat-groups";
    public const string TravelGroup = "travel-groups";
    public const string RecalledContent = "Tin nhắn đã được thu hồi";

    public static string? Preview(IChatMessageActions? actions, string kind, long groupId, long? messageId, string? content)
    {
        if (content is null || messageId is null) return content;
        var value = actions?.Read(kind, groupId, messageId.Value, content).Content ?? content;
        const string prefix = "tripmate:reply:";
        if (!value.StartsWith(prefix, StringComparison.Ordinal)) return value;
        var newline = value.IndexOf('\n');
        return newline > prefix.Length && long.TryParse(value.AsSpan(prefix.Length, newline - prefix.Length), out var id)
            && id > 0 && newline < value.Length - 1 ? value[(newline + 1)..] : value;
    }
}
