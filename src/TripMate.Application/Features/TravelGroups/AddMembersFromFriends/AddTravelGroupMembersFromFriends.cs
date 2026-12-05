using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.TravelGroups.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.TravelGroups.AddMembersFromFriends;

public sealed record AddTravelGroupMembersFromFriendsCommand(
    long GroupId,
    long ActorUserId,
    long[]? FriendUserIds) : IRequest<Result<AddTravelGroupMembersFromFriendsResponse>>;

public sealed record AddTravelGroupMembersFromFriendsResponse(
    long GroupId,
    int AddedCount,
    int TotalActiveMembers);

public sealed class AddTravelGroupMembersFromFriendsCommandHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<AddTravelGroupMembersFromFriendsCommand, Result<AddTravelGroupMembersFromFriendsResponse>>
{
    public async Task<Result<AddTravelGroupMembersFromFriendsResponse>> Handle(
        AddTravelGroupMembersFromFriendsCommand request,
        CancellationToken cancellationToken)
    {
        if (request.GroupId <= 0 || request.FriendUserIds is null)
        {
            return Result.Failure<AddTravelGroupMembersFromFriendsResponse>(
                "TravelGroup.InvalidRequest",
                "Valid group ID and friend user IDs are required.");
        }

        var candidateIds = request.FriendUserIds
            .Where(id => id > 0 && id != request.ActorUserId)
            .Distinct()
            .ToArray();

        if (candidateIds.Length == 0 || candidateIds.Length > 50)
        {
            return Result.Failure<AddTravelGroupMembersFromFriendsResponse>(
                "TravelGroup.InvalidRequest",
                "Select between 1 and 50 friends to add.");
        }

        var actorActive = await dbContext.Users
            .AsNoTracking()
            .AnyAsync(u => u.Id == request.ActorUserId && u.Status == AccountStatus.Active, cancellationToken);
        if (!actorActive)
        {
            return Result.Failure<AddTravelGroupMembersFromFriendsResponse>(
                TravelGroupErrorCodes.ActiveMembershipRequired,
                "An active account is required.");
        }

        var travelGroup = await dbContext.TravelGroups
            .FirstOrDefaultAsync(g => g.Id == request.GroupId, cancellationToken);
        if (travelGroup is null)
        {
            return Result.Failure<AddTravelGroupMembersFromFriendsResponse>(
                TravelGroupErrorCodes.GroupNotFound,
                "Travel group not found.");
        }

        if (travelGroup.Status != TravelGroupStatus.Active)
        {
            return Result.Failure<AddTravelGroupMembersFromFriendsResponse>(
                TravelGroupErrorCodes.GroupClosed,
                "This travel group is no longer active.");
        }

        var actorIsActiveMember = await dbContext.GroupMembers
            .AsNoTracking()
            .AnyAsync(
                m => m.GroupId == request.GroupId
                    && m.UserId == request.ActorUserId
                    && m.Status == GroupMemberStatus.Active,
                cancellationToken);
        if (!actorIsActiveMember)
        {
            return Result.Failure<AddTravelGroupMembersFromFriendsResponse>(
                TravelGroupErrorCodes.ActiveMembershipRequired,
                "Only active members of this travel group can add friends.");
        }

        // Verify all target users are active accounts and accepted friends of the actor.
        var activeFriendUserIds = await dbContext.Users
            .AsNoTracking()
            .Where(u => candidateIds.Contains(u.Id) && u.Status == AccountStatus.Active)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        if (activeFriendUserIds.Count != candidateIds.Length)
        {
            return Result.Failure<AddTravelGroupMembersFromFriendsResponse>(
                "TravelGroup.InvalidFriend",
                "One or more selected users are not active.");
        }

        var acceptedFriendIds = await dbContext.Friendships
            .AsNoTracking()
            .Where(f => f.Status == Friendship.Accepted
                && ((f.LowerUserId == request.ActorUserId && candidateIds.Contains(f.UpperUserId))
                    || (f.UpperUserId == request.ActorUserId && candidateIds.Contains(f.LowerUserId))))
            .Select(f => f.LowerUserId == request.ActorUserId ? f.UpperUserId : f.LowerUserId)
            .ToListAsync(cancellationToken);

        if (acceptedFriendIds.Count != candidateIds.Length)
        {
            return Result.Failure<AddTravelGroupMembersFromFriendsResponse>(
                TravelGroupErrorCodes.ActiveMembershipRequired,
                "You can only add accepted friends directly to this travel group.");
        }

        var existingMembers = await dbContext.GroupMembers
            .Where(m => m.GroupId == request.GroupId && candidateIds.Contains(m.UserId))
            .ToDictionaryAsync(m => m.UserId, cancellationToken);

        var now = dateTimeProvider.UtcNow;
        var addedCount = 0;
        foreach (var friendId in candidateIds)
        {
            if (existingMembers.TryGetValue(friendId, out var existing))
            {
                if (existing.Status == GroupMemberStatus.Active) continue;
                existing.Reactivate(now);
                addedCount++;
            }
            else
            {
                dbContext.GroupMembers.Add(GroupMember.CreateMember(travelGroup, friendId, now));
                addedCount++;
            }
        }

        if (addedCount > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var totalActive = await dbContext.GroupMembers
            .AsNoTracking()
            .CountAsync(m => m.GroupId == request.GroupId && m.Status == GroupMemberStatus.Active, cancellationToken);

        return Result.Success(new AddTravelGroupMembersFromFriendsResponse(
            request.GroupId,
            addedCount,
            totalActive));
    }
}