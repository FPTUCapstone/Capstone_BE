using System.Globalization;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

using TripMate.Api.Realtime;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.ChatGroups;
using TripMate.Application.Features.TravelGroups.Chat;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[ApiController]
[Authorize]
[Route("api/v1/{kind}/{groupId:long}/avatar")]
public sealed class GroupAvatarsController(
    IApplicationDbContext db,
    ICurrentUserService user,
    IConfiguration configuration,
    IWebHostEnvironment environment,
    ISender sender,
    IHubContext<GroupChatHub> hubContext,
    IChatGroupNotifier chatGroupNotifier,
    ILogger<GroupAvatarsController> logger) : ControllerBase
{
    private const int MaxBytes = 2 * 1024 * 1024;

    public sealed record GroupAvatarUploadRequest(string? Base64);

    [HttpPut]
    [RequestSizeLimit(3 * 1024 * 1024)]
    public async Task<IActionResult> Upload(
        string kind,
        long groupId,
        [FromBody] GroupAvatarUploadRequest request,
        CancellationToken ct)
    {
        if (kind is not ("travel-groups" or "chat-groups")) return NotFound();
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, write: true, ct)) return Forbid();

        if (string.IsNullOrEmpty(request.Base64) || request.Base64.Length > ((MaxBytes + 2) / 3) * 4)
        {
            return BadRequest();
        }

        var buffer = new byte[MaxBytes];
        if (!Convert.TryFromBase64String(request.Base64, buffer, out var size) || size == 0 ||
            !DetectType(buffer.AsSpan(0, size), out _))
        {
            return BadRequest();
        }

        var avatarId = Guid.NewGuid();
        var directory = AvatarDirectory(kind, groupId);
        Directory.CreateDirectory(directory);
        var path = AvatarPath(kind, groupId, avatarId);
        var staging = path + ".tmp";
        var savedFile = false;
        try
        {
            await using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await file.WriteAsync(buffer.AsMemory(0, size), ct);
            }

            System.IO.File.Move(staging, path);
            savedFile = true;

            var avatarUrl = $"/api/v1/{kind}/{groupId}/avatar/{avatarId:D}";
            if (kind == "travel-groups")
            {
                var group = await db.TravelGroups.SingleAsync(g => g.Id == groupId, ct);
                group.SetAvatarUrl(avatarUrl);
            }
            else
            {
                var group = await db.ChatGroups.Include(g => g.Members).SingleAsync(g => g.Id == groupId, ct);
                group.SetAvatar(actor, avatarUrl);
            }

            await db.SaveChangesAsync(ct);
            await NotifyChangedAsync(kind, groupId, ct);
            return Ok(new { avatarUrl });
        }
        catch
        {
            if (savedFile)
            {
                System.IO.File.Delete(path);
            }

            throw;
        }
        finally
        {
            System.IO.File.Delete(staging);
        }
    }

    [HttpDelete]
    public async Task<IActionResult> Remove(string kind, long groupId, CancellationToken ct)
    {
        if (kind is not ("travel-groups" or "chat-groups")) return NotFound();
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, write: true, ct)) return Forbid();

        if (kind == "travel-groups")
        {
            var group = await db.TravelGroups.SingleAsync(g => g.Id == groupId, ct);
            group.SetAvatarUrl(null);
        }
        else
        {
            var group = await db.ChatGroups.Include(g => g.Members).SingleAsync(g => g.Id == groupId, ct);
            group.SetAvatar(actor, null);
        }

        await db.SaveChangesAsync(ct);
        await NotifyChangedAsync(kind, groupId, ct);
        return Ok(new { avatarUrl = (string?)null });
    }

    [HttpGet("{avatarId:guid}")]
    public async Task<IActionResult> Download(string kind, long groupId, Guid avatarId, CancellationToken ct)
    {
        if (kind is not ("travel-groups" or "chat-groups")) return NotFound();
        if (user.UserId is not { } actor) return Unauthorized();
        if (!await CanAccess(kind, groupId, actor, write: false, ct)) return Forbid();

        var path = AvatarPath(kind, groupId, avatarId);
        if (!System.IO.File.Exists(path)) return NotFound();
        var bytes = await System.IO.File.ReadAllBytesAsync(path, ct);
        if (!DetectType(bytes, out var type)) return NotFound();

        Response.Headers.CacheControl = "private, max-age=3600";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(bytes, type);
    }

    private async Task NotifyChangedAsync(string kind, long groupId, CancellationToken ct)
    {
        try
        {
            if (kind == "travel-groups")
            {
                var recipients = await sender.Send(new GetGroupChatRecipientsQuery(groupId), ct);
                await hubContext.Clients.Users(recipients).SendAsync("ConversationChanged", new { groupId }, ct);
            }
            else
            {
                await chatGroupNotifier.NotifyAsync(groupId, false, ct);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Group avatar change notification failed for {Kind} {GroupId}.", kind, groupId);
        }
    }

    private Task<bool> CanAccess(string kind, long groupId, long actor, bool write, CancellationToken ct) =>
        kind switch
        {
            "travel-groups" => db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == actor
                && m.Status == GroupMemberStatus.Active
                && (!write || (m.TravelGroup.Status == TravelGroupStatus.Active && m.TravelGroup.ClosedAtUtc == null)), ct),
            "chat-groups" => db.ChatGroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == actor
                && (!write || !m.Group.IsClosed), ct),
            _ => Task.FromResult(false)
        };

    private string AvatarDirectory(string kind, long groupId) =>
        Path.Combine(
            configuration["ChatImages:Root"] ?? Path.Combine(environment.ContentRootPath, "App_Data", "chat-images"),
            kind,
            groupId.ToString(CultureInfo.InvariantCulture),
            "avatars");

    private string AvatarPath(string kind, long groupId, Guid avatarId) =>
        Path.Combine(AvatarDirectory(kind, groupId), avatarId.ToString("N"));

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