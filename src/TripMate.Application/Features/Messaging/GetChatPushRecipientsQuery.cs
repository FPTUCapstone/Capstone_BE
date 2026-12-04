using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Messaging;

public sealed record ChatPushRecipientContext(
    string ConversationTitle,
    IReadOnlyCollection<long> RecipientUserIds);

public sealed record GetChatPushRecipientsQuery(
    string ConversationKind,
    long ConversationId,
    long ExcludeUserId) : IRequest<ChatPushRecipientContext>;

public sealed class GetChatPushRecipientsQueryHandler(IApplicationDbContext db)
    : IRequestHandler<GetChatPushRecipientsQuery, ChatPushRecipientContext>
{
    public async Task<ChatPushRecipientContext> Handle(
        GetChatPushRecipientsQuery request,
        CancellationToken cancellationToken)
    {
        if (request.ConversationId <= 0)
        {
            return new ChatPushRecipientContext(string.Empty, []);
        }

        switch (request.ConversationKind)
        {
            case ItineraryShare.TravelGroup:
                {
                    var groupName = await db.TravelGroups.AsNoTracking()
                        .Where(g => g.Id == request.ConversationId)
                        .Select(g => g.Name)
                        .SingleOrDefaultAsync(cancellationToken) ?? string.Empty;
                    var recipients = await db.GroupMembers.AsNoTracking()
                        .Where(m => m.GroupId == request.ConversationId
                            && m.UserId != request.ExcludeUserId
                            && m.Status == GroupMemberStatus.Active
                            && m.User.Status == AccountStatus.Active)
                        .Select(m => m.UserId)
                        .Distinct()
                        .ToArrayAsync(cancellationToken);
                    return new ChatPushRecipientContext(groupName, recipients);
                }

            case ItineraryShare.ChatGroup:
                {
                    var groupName = await db.ChatGroups.AsNoTracking()
                        .Where(g => g.Id == request.ConversationId)
                        .Select(g => g.GroupName)
                        .SingleOrDefaultAsync(cancellationToken) ?? string.Empty;
                    var recipients = await db.ChatGroupMembers.AsNoTracking()
                        .Where(m => m.GroupId == request.ConversationId
                            && m.UserId != request.ExcludeUserId
                            && m.User.Status == AccountStatus.Active)
                        .Select(m => m.UserId)
                        .Distinct()
                        .ToArrayAsync(cancellationToken);
                    return new ChatPushRecipientContext(groupName, recipients);
                }

            case ItineraryShare.Direct:
                {
                    var pair = await db.DirectConversations.AsNoTracking()
                        .Where(c => c.Id == request.ConversationId)
                        .Select(c => new { c.LowerUserId, c.UpperUserId })
                        .SingleOrDefaultAsync(cancellationToken);
                    if (pair is null)
                    {
                        return new ChatPushRecipientContext(string.Empty, []);
                    }

                    var otherId = pair.LowerUserId == request.ExcludeUserId ? pair.UpperUserId : pair.LowerUserId;
                    return otherId > 0 && otherId != request.ExcludeUserId
                        ? new ChatPushRecipientContext(string.Empty, [otherId])
                        : new ChatPushRecipientContext(string.Empty, []);
                }

            default:
                return new ChatPushRecipientContext(string.Empty, []);
        }
    }
}
