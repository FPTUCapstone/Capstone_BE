using System.Globalization;

using TripMate.Application.Common.Interfaces;

namespace TripMate.Api.Common;

public sealed class FileChatMessageActions(IConfiguration configuration, IWebHostEnvironment environment) : IChatMessageActions
{
    public string GroupDirectory(string kind, long groupId) =>
        Path.Combine(configuration["ChatImages:Root"] ?? Path.Combine(environment.ContentRootPath, "App_Data", "chat-images"),
            kind, groupId.ToString(CultureInfo.InvariantCulture));

    public string ReactionDirectory(string kind, long groupId, long messageId) =>
        Path.Combine(GroupDirectory(kind, groupId), "reactions", messageId.ToString(CultureInfo.InvariantCulture));

    public ChatMessageContent Read(string kind, long conversationId, long messageId, string content)
    {
        var directory = ReactionDirectory(kind, conversationId, messageId);
        if (File.Exists(Path.Combine(directory, "recalled")))
            return new(ChatMessagePresentation.RecalledContent, true, false);
        var edit = ReadEdit(directory);
        return new(edit ?? content, false, edit is not null);
    }

    private static string? ReadEdit(string directory)
    {
        var path = Path.Combine(directory, "edited");
        if (!File.Exists(path)) return null;
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
