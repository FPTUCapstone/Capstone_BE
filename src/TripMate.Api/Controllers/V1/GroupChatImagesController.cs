using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[ApiController]
[Authorize]
[Route("api/v1/{kind}/{groupId:long}/chat-images")]
public sealed class GroupChatImagesController(
    IApplicationDbContext db, ICurrentUserService user, IConfiguration configuration,
    IWebHostEnvironment environment) : ControllerBase
{
    private const int MaxBytes = 2 * 1024 * 1024;

    public sealed record UploadRequest(string? Base64);

    [HttpPost]
    [RequestSizeLimit(3 * 1024 * 1024)]
    public async Task<IActionResult> Upload(string kind, long groupId, UploadRequest request, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, true, ct)) return Forbid();
        if (string.IsNullOrEmpty(request.Base64) || request.Base64.Length > ((MaxBytes + 2) / 3) * 4)
            return BadRequest();
        var buffer = new byte[MaxBytes];
        if (!Convert.TryFromBase64String(request.Base64, buffer, out var size) || size == 0 ||
            !DetectType(buffer.AsSpan(0, size), out _)) return BadRequest();

        var id = Guid.NewGuid();
        Directory.CreateDirectory(GroupDirectory(kind, groupId));
        var path = ImagePath(kind, groupId, id);
        var staging = path + ".tmp";
        try
        {
            await using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await file.WriteAsync(buffer.AsMemory(0, size), ct);
            }

            System.IO.File.Move(staging, path);
        }
        finally
        {
            System.IO.File.Delete(staging);
        }
        return Ok(new { imageId = id });
    }

    public sealed record BatchUploadRequest(string?[]? Images);

    [HttpPost("batch")]
    [RequestSizeLimit(9 * 1024 * 1024)]
    public async Task<IActionResult> UploadBatch(string kind, long groupId, BatchUploadRequest request, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, true, ct)) return Forbid();
        if (request.Images is not { Length: >= 1 and <= 5 } images) return BadRequest();

        var decoded = new List<byte[]>(images.Length);
        var totalBytes = 0;
        foreach (var image in images)
        {
            if (string.IsNullOrEmpty(image) || image.Length > ((MaxBytes + 2) / 3) * 4) return BadRequest();
            var buffer = new byte[MaxBytes];
            if (!Convert.TryFromBase64String(image, buffer, out var size) ||
                !DetectType(buffer.AsSpan(0, size), out _)) return BadRequest();
            totalBytes += size;
            if (totalBytes > 6 * 1024 * 1024) return BadRequest();
            decoded.Add(buffer[..size]);
        }

        Directory.CreateDirectory(GroupDirectory(kind, groupId));
        var ids = decoded.Select(_ => Guid.NewGuid()).ToArray();
        var paths = ids.Select(id => ImagePath(kind, groupId, id)).ToArray();
        var completed = false;
        try
        {
            for (var i = 0; i < paths.Length; i++)
            {
                await System.IO.File.WriteAllBytesAsync(paths[i] + ".tmp", decoded[i], ct);
            }

            foreach (var path in paths) System.IO.File.Move(path + ".tmp", path);
            completed = true;
            return Ok(new { imageIds = ids });
        }
        finally
        {
            if (!completed)
            {
                foreach (var path in paths)
                {
                    System.IO.File.Delete(path + ".tmp");
                    System.IO.File.Delete(path);
                }
            }
        }
    }
    [HttpGet("{imageId:guid}")]
    public async Task<IActionResult> Download(string kind, long groupId, Guid imageId, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, false, ct)) return Forbid();
        var path = ImagePath(kind, groupId, imageId);
        if (!System.IO.File.Exists(path)) return NotFound();
        var bytes = await System.IO.File.ReadAllBytesAsync(path, ct);
        if (!DetectType(bytes, out var type)) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(bytes, type);
    }

    public sealed record ReactionRequest(string? Emoji);
    private static readonly string[] ReactionChoices = ["👍", "❤️", "😂", "😮", "😢", "🙏"];

    [HttpGet("actions/{messageId:long}")]
    public async Task<IActionResult> MessageDetails(string kind, long groupId, long messageId, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, false, ct)) return Forbid();
        var message = await FindMessage(kind, groupId, messageId, ct);
        if (message is null) return NotFound();
        var directory = ReactionDirectory(kind, groupId, messageId);
        var recalled = System.IO.File.Exists(Path.Combine(directory, "recalled"));
        var edit = recalled ? null : ReadEdit(directory);
        return Ok(new
        {
            message.SenderName,
            Content = recalled ? "Tin nhắn đã được thu hồi" : edit ?? message.Content,
            recalled,
            edited = edit is not null,
            pinned = !recalled && System.IO.File.Exists(Path.Combine(directory, "pinned")),
            reactions = ReadReactions(kind, groupId, messageId, actor)
        });
    }

    [HttpPut("actions/{messageId:long}/reaction")]
    public async Task<IActionResult> React(string kind, long groupId, long messageId, ReactionRequest request, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, true, ct)) return Forbid();
        if (request.Emoji is not null && !ReactionChoices.Contains(request.Emoji)) return BadRequest();
        if (await FindMessage(kind, groupId, messageId, ct) is null) return NotFound();

        var directory = ReactionDirectory(kind, groupId, messageId);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, actor.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (request.Emoji is null)
        {
            System.IO.File.Delete(path);
        }
        else
        {
            var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await System.IO.File.WriteAllTextAsync(staging, request.Emoji, ct);
                System.IO.File.Move(staging, path, overwrite: true);
            }
            finally
            {
                System.IO.File.Delete(staging);
            }
        }

        return Ok(ReadReactions(kind, groupId, messageId, actor));
    }

    public sealed record UpdateMessageRequest(string Operation, string? Content);

    [HttpPut("actions/{messageId:long}")]
    public async Task<IActionResult> UpdateMessage(string kind, long groupId, long messageId, UpdateMessageRequest request, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, true, ct)) return Forbid();
        var message = await FindMessage(kind, groupId, messageId, ct);
        if (message is null) return NotFound();

        var directory = ReactionDirectory(kind, groupId, messageId);
        var content = request.Content?.Trim();
        string file;
        switch (request.Operation)
        {
            case "edit":
                if (message.SenderId != actor) return Forbid();
                if (!message.IsText || message.Content.StartsWith("tripmate:", StringComparison.Ordinal) ||
                    content is not { Length: >= 1 and <= 4000 } || content.StartsWith("tripmate:", StringComparison.Ordinal))
                    return BadRequest();
                if (System.IO.File.Exists(Path.Combine(directory, "recalled"))) return Conflict();
                file = "edited";
                break;
            case "recall":
                if (message.SenderId != actor) return Forbid();
                file = "recalled";
                break;
            case "pin":
            case "unpin":
                if (request.Operation == "pin" && System.IO.File.Exists(Path.Combine(directory, "recalled"))) return Conflict();
                file = "pinned";
                break;
            default:
                return BadRequest();
        }

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, file);
        if (request.Operation == "unpin")
        {
            System.IO.File.Delete(path);
        }
        else
        {
            var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await System.IO.File.WriteAllTextAsync(staging, request.Operation == "edit" ? content! : "", ct);
                System.IO.File.Move(staging, path, overwrite: true);
            }
            finally
            {
                System.IO.File.Delete(staging);
            }
        }
        return NoContent();
    }

    [HttpGet("actions/pinned")]
    public async Task<IActionResult> PinnedMessages(string kind, long groupId, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, false, ct)) return Forbid();
        var directory = Path.Combine(GroupDirectory(kind, groupId), "reactions");
        var result = new List<object>();
        if (!Directory.Exists(directory)) return Ok(result);

        foreach (var path in Directory.EnumerateDirectories(directory)
            .Where(path => System.IO.File.Exists(Path.Combine(path, "pinned")) &&
                !System.IO.File.Exists(Path.Combine(path, "recalled")))
            .OrderByDescending(path => System.IO.File.GetLastWriteTimeUtc(Path.Combine(path, "pinned")))
            .Take(20))
        {
            if (!long.TryParse(Path.GetFileName(path), out var id)) continue;
            var message = await FindMessage(kind, groupId, id, ct);
            if (message is not null)
                result.Add(new { id, message.SenderName, content = ReadEdit(path) ?? message.Content });
        }
        return Ok(result);
    }

    private static string? ReadEdit(string directory)
    {
        try { return System.IO.File.ReadAllText(Path.Combine(directory, "edited")); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private sealed record MessageInfo(string SenderName, string Content, long SenderId, bool IsText);

    private Task<MessageInfo?> FindMessage(string kind, long groupId, long messageId, CancellationToken ct) =>
        kind switch
        {
            "direct-conversations" => db.DirectMessages.Where(m => m.ConversationId == groupId && m.Id == messageId)
                .Select(m => new MessageInfo(db.Users.Where(u => u.Id == m.SenderUserId).Select(u => u.FullName).FirstOrDefault() ?? "", m.Content, m.SenderUserId, true)).SingleOrDefaultAsync(ct),
            "chat-groups" => db.ChatGroupMessages.Where(m => m.GroupId == groupId && m.Id == messageId)
                .Select(m => new MessageInfo(db.Users.Where(u => u.Id == m.SenderUserId).Select(u => u.FullName).FirstOrDefault() ?? "", m.Content, m.SenderUserId, true)).SingleOrDefaultAsync(ct),
            "travel-groups" => db.GroupMessages.Where(m => m.GroupId == groupId && m.Id == messageId)
                .Select(m => new MessageInfo(m.SenderUser.FullName, m.Content, m.SenderUserId, m.MessageType == "text")).SingleOrDefaultAsync(ct),
            _ => Task.FromResult<MessageInfo?>(null)
        };

    private string ReactionDirectory(string kind, long groupId, long messageId) =>
        Path.Combine(GroupDirectory(kind, groupId), "reactions", messageId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private object ReadReactions(string kind, long groupId, long messageId, long actor)
    {
        var directory = ReactionDirectory(kind, groupId, messageId);
        var counts = new Dictionary<string, int>();
        string? mine = null;
        if (Directory.Exists(directory))
        {
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                if (!long.TryParse(Path.GetFileName(path), out var owner)) continue;
                string emoji;
                try { emoji = System.IO.File.ReadAllText(path); }
                catch (FileNotFoundException) { continue; }
                counts[emoji] = counts.GetValueOrDefault(emoji) + 1;
                if (owner == actor) mine = emoji;
            }
        }
        return new { counts, mine };
    }

    private Task<bool> CanAccess(string kind, long groupId, long actor, bool write, CancellationToken ct) =>
        kind switch
        {
            "direct-conversations" => db.DirectConversations.AnyAsync(c => c.Id == groupId
                && (c.LowerUserId == actor || c.UpperUserId == actor)
                && c.LowerUser.Status == AccountStatus.Active && c.UpperUser.Status == AccountStatus.Active, ct),
            "travel-groups" => db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == actor
                && m.Status == GroupMemberStatus.Active && (!write || m.TravelGroup.Status == TravelGroupStatus.Active), ct),
            "chat-groups" => db.ChatGroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == actor
                && (!write || !m.Group.IsClosed), ct),
            _ => Task.FromResult(false)
        };

    private string GroupDirectory(string kind, long groupId) =>
        Path.Combine(configuration["ChatImages:Root"] ?? Path.Combine(environment.ContentRootPath, "App_Data", "chat-images"),
            kind, groupId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private string ImagePath(string kind, long groupId, Guid imageId) =>
        Path.Combine(GroupDirectory(kind, groupId), imageId.ToString("N"));

    private static bool DetectType(ReadOnlySpan<byte> bytes, out string type)
    {
        type = bytes switch
        {
            _ when bytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff }) => "image/jpeg",
            _ when bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }) => "image/png",
            _ when bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8) => "image/webp",
            _ => string.Empty
        };
        return type.Length > 0;
    }
}