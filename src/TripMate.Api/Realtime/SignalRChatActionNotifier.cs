using System.Globalization;

using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Enums;

namespace TripMate.Api.Realtime;

public sealed class SignalRChatActionNotifier(
    IApplicationDbContext db, IHubContext<DirectChatHub> direct, IHubContext<GroupChatHub> groups,
    ILogger<SignalRChatActionNotifier> logger)
{
    public async Task FriendshipChanged(long actorId, long otherUserId)
    {
        try
        {
            await direct.Clients.Users(UserIds([actorId, otherUserId])).SendAsync("FriendshipChanged");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Friendship change notification failed");
        }
    }

    public async Task MessageChanged(string kind, long groupId, long messageId)
    {
        try
        {
            var recipients = kind switch
            {
                ChatMessagePresentation.Direct => await GetDirectRecipients(groupId),
                ChatMessagePresentation.ChatGroup => await db.ChatGroupMembers.AsNoTracking()
                    .Where(m => m.GroupId == groupId && m.User.Status == AccountStatus.Active).Select(m => m.UserId).ToListAsync(),
                ChatMessagePresentation.TravelGroup => await db.GroupMembers.AsNoTracking()
                    .Where(m => m.GroupId == groupId && m.Status == GroupMemberStatus.Active && m.User.Status == AccountStatus.Active)
                    .Select(m => m.UserId).ToListAsync(),
                _ => []
            };
            var clients = kind == ChatMessagePresentation.Direct ? direct.Clients : groups.Clients;
            await clients.Users(UserIds(recipients)).SendAsync("MessageActionChanged", new { kind, groupId, messageId });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Message action notification failed for {Kind} {GroupId}", kind, groupId);
        }
    }

    private async Task<List<long>> GetDirectRecipients(long groupId)
    {
        var pair = await db.DirectConversations.AsNoTracking()
            .Where(c => c.Id == groupId && c.LowerUser.Status == AccountStatus.Active && c.UpperUser.Status == AccountStatus.Active)
            .Select(c => new { c.LowerUserId, c.UpperUserId }).SingleOrDefaultAsync();
        return pair is null ? [] : [pair.LowerUserId, pair.UpperUserId];
    }

    private static string[] UserIds(IEnumerable<long> ids) =>
        ids.Select(id => id.ToString(CultureInfo.InvariantCulture)).Distinct().ToArray();
}
