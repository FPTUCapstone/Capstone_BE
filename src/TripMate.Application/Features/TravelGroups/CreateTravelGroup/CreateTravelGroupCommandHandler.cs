using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.TravelGroups.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.TravelGroups.CreateTravelGroup;

/**
 * [UC-17] Create Travel Group Command Handler
 * Creates a travel group linked to an itinerary and assigns the creator as Host member.
 *
 * Input:
 *   - ItineraryId (long): Target itinerary ID (must exist in planning.Itineraries and belong to creator).
 *   - GroupName (string): Group name, max 150 characters (required).
 *   - HostUserId (long): ID of the authenticated traveler creating the group.
 *
 * Output:
 *   - Success: Result<CreateTravelGroupResponse> with the created group details.
 *   - Failure: Error 404 (ItineraryNotFound) if itinerary does not exist or does not belong to user.
 */
public class CreateTravelGroupCommandHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider dateTimeProvider,
    ITravelGroupCreationLock creationLock)
    : IRequestHandler<CreateTravelGroupCommand, Result<CreateTravelGroupResponse>>
{
    public async Task<Result<CreateTravelGroupResponse>> Handle(
        CreateTravelGroupCommand request,
        CancellationToken cancellationToken)
    {
        return await dbContext.ExecuteInSerializableTransactionAsync(async transactionCancellationToken =>
        {
            await creationLock.AcquireAsync(
                request.HostUserId,
                request.IdempotencyKey,
                transactionCancellationToken);

            // Null for a single-day itinerary, for one of another traveler and for one that does not exist.
            var tripId = await dbContext.Itineraries
                .Where(itinerary => itinerary.Id == request.ItineraryId
                    && itinerary.TravelerUserId == request.HostUserId)
                .Select(itinerary => itinerary.SchedulingRequest!.TripId)
                .FirstOrDefaultAsync(transactionCancellationToken);
            if (tripId is { } lockedTripId)
            {
                await creationLock.AcquireTripAsync(lockedTripId, transactionCancellationToken);
            }

            var previousRequest = await dbContext.TravelGroupCreationRequests
                .Include(operation => operation.TravelGroup)
                .FirstOrDefaultAsync(
                    operation => operation.TravelerUserId == request.HostUserId
                        && operation.IdempotencyKey == request.IdempotencyKey,
                    transactionCancellationToken);

            if (previousRequest is not null)
            {
                if (previousRequest.ItineraryId != request.ItineraryId
                    || !string.Equals(
                        previousRequest.GroupName,
                        request.GroupName.Trim(),
                        StringComparison.Ordinal))
                {
                    return Result.Failure<CreateTravelGroupResponse>(
                        TravelGroupErrorCodes.IdempotencyKeyPayloadMismatch,
                        "The Idempotency-Key was already used with different request data.");
                }

                return Result.Success(ToResponse(previousRequest.TravelGroup));
            }

            var candidateIds = (request.MemberUserIds ?? [])
                .Where(id => id > 0 && id != request.HostUserId)
                .Distinct()
                .ToArray();

            if (candidateIds.Length == 0 || candidateIds.Length > 50)
            {
                return Result.Failure<CreateTravelGroupResponse>(
                    "TravelGroup.InvalidRequest",
                    "Select between 1 and 50 friends to create a travel group.");
            }

            // Step 1: Validate itinerary existence and ownership (BR-41).
            var itinerary = await dbContext.Itineraries.FirstOrDefaultAsync(
                itinerary => itinerary.Id == request.ItineraryId,
                transactionCancellationToken);

            if (itinerary is null || itinerary.TravelerUserId != request.HostUserId)
            {
                return Result.Failure<CreateTravelGroupResponse>(
                    TravelGroupErrorCodes.ItineraryNotFound,
                    "The specified itinerary does not exist or is inaccessible.");
            }

            if (tripId is not null
                && await dbContext.TravelGroups.AnyAsync(
                    group => group.TripId == tripId && group.Status == TravelGroupStatus.Active,
                    transactionCancellationToken))
            {
                return Result.Failure<CreateTravelGroupResponse>(
                    TravelGroupErrorCodes.TripAlreadyGrouped,
                    "This trip already has a travel group.");
            }

            var activeFriendIds = await dbContext.Users
                .AsNoTracking()
                .Where(u => candidateIds.Contains(u.Id) && u.Status == AccountStatus.Active)
                .Select(u => u.Id)
                .ToListAsync(transactionCancellationToken);

            if (activeFriendIds.Count != candidateIds.Length)
            {
                return Result.Failure<CreateTravelGroupResponse>(
                    "TravelGroup.InvalidFriend",
                    "One or more selected users are not active.");
            }

            var acceptedFriendIds = await dbContext.Friendships
                .AsNoTracking()
                .Where(f => f.Status == Friendship.Accepted
                    && ((f.LowerUserId == request.HostUserId && candidateIds.Contains(f.UpperUserId))
                        || (f.UpperUserId == request.HostUserId && candidateIds.Contains(f.LowerUserId))))
                .Select(f => f.LowerUserId == request.HostUserId ? f.UpperUserId : f.LowerUserId)
                .ToListAsync(transactionCancellationToken);

            if (acceptedFriendIds.Count != candidateIds.Length)
            {
                return Result.Failure<CreateTravelGroupResponse>(
                    TravelGroupErrorCodes.ActiveMembershipRequired,
                    "You can only invite accepted friends when creating a travel group.");
            }

            var now = dateTimeProvider.UtcNow;
            var travelGroup = TravelGroup.Create(
                itinerary.Id,
                request.HostUserId,
                request.GroupName,
                now,
                tripId);
            var hostMember = GroupMember.CreateHost(
                travelGroup,
                request.HostUserId,
                now);
            travelGroup.AddMember(hostMember);
            dbContext.TravelGroups.Add(travelGroup);
            dbContext.GroupMembers.Add(hostMember);
            foreach (var friendId in candidateIds)
            {
                var friendMember = GroupMember.CreateMember(travelGroup, friendId, now);
                travelGroup.AddMember(friendMember);
                dbContext.GroupMembers.Add(friendMember);
            }
            var operation = TravelGroupCreationRequest.Create(
                request.HostUserId,
                request.IdempotencyKey,
                request.ItineraryId,
                travelGroup.Name,
                travelGroup,
                now);
            dbContext.TravelGroupCreationRequests.Add(operation);
            await dbContext.SaveChangesAsync(transactionCancellationToken);

            return Result.Success(ToResponse(travelGroup));
        }, cancellationToken);
    }

    private static CreateTravelGroupResponse ToResponse(TravelGroup travelGroup) =>
        new(
            travelGroup.Id,
            travelGroup.Name ?? string.Empty,
            travelGroup.ItineraryId,
            travelGroup.HostUserId,
            travelGroup.CreatedAtUtc,
            travelGroup.GroupMembers.Count(m => m.Status == GroupMemberStatus.Active),
            travelGroup.AvatarUrl,
            travelGroup.TripId);
}