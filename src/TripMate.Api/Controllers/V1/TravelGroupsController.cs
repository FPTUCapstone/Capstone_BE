using System.Globalization;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.SignalR;

using TripMate.Api.Common;
using TripMate.Api.Controllers.V1.Requests;
using TripMate.Api.Realtime;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.TravelGroups.AddMembersFromFriends;
using TripMate.Application.Features.TravelGroups.Chat;
using TripMate.Application.Features.TravelGroups.CreateTravelGroup;
using TripMate.Application.Features.TravelGroups.GetInvitation;
using TripMate.Application.Features.TravelGroups.GetMembers;
using TripMate.Application.Features.TravelGroups.HostManagement;
using TripMate.Application.Features.TravelGroups.JoinTravelGroup;
using TripMate.Application.Features.TravelGroups.LeaveTravelGroup;
using TripMate.Application.Features.TravelGroups.ManageInvitation;
using TripMate.Application.Features.TravelGroups.RemoveGroupMember;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

/**
 * [UC-17] Travel Groups Controller
 * Manages travel group creation and group lifecycle operations.
 *
 * Route: POST /api/v1/travel-groups
 * Input: CreateTravelGroupRequest (ItineraryId, GroupName)
 * Output: 201 Created with CreateTravelGroupResponse | 400 Bad Request | 401 Unauthorized | 403 Forbidden | 404 Not Found
 */
[Authorize(Roles = $"{nameof(UserRole.Traveler)},{nameof(UserRole.TourOperator)}")]
[Route("api/v1/travel-groups")]
public class TravelGroupsController(
    ISender sender,
    ICurrentUserService currentUserService,
    IHubContext<GroupChatHub> hubContext,
    ILogger<TravelGroupsController> logger) : ApiControllerBase(sender)
{
    public sealed record AddTravelGroupMembersFromFriendsRequest(long[]? FriendUserIds);

    [HttpPost("{groupId:long}/members/from-friends")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(AddTravelGroupMembersFromFriendsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddMembersFromFriends(
        long groupId,
        [FromBody] AddTravelGroupMembersFromFriendsRequest request,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue) return Unauthorized();

        var result = await Sender.Send(
            new AddTravelGroupMembersFromFriendsCommand(groupId, currentUserService.UserId.Value, request.FriendUserIds),
            cancellationToken);
        if (result.IsFailure) return HandleFailure(result);

        try
        {
            var recipients = await Sender.Send(new GetGroupChatRecipientsQuery(groupId), cancellationToken);
            await hubContext.Clients.Users(recipients).SendAsync(
                "ConversationChanged", new { groupId }, cancellationToken);
        }
        catch (Exception)
        {
            logger.LogWarning("Travel group add-friends notification could not be delivered after persistence.");
        }

        return Ok(result.Value);
    }

    [HttpPut("{groupId:long}/name")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(RenameTravelGroupResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Rename(
        long groupId, [FromBody] RenameTravelGroupRequest request, CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue) return Unauthorized();

        var result = await Sender.Send(new RenameTravelGroupCommand(
            groupId, currentUserService.UserId.Value, request.Name), cancellationToken);
        if (result.IsFailure) return HandleFailure(result);

        // Sender returns after the handler's transaction commits. Notify only current
        // authorized recipients, and keep a transport failure from undoing HTTP success.
        try
        {
            var recipients = await Sender.Send(new GetGroupChatRecipientsQuery(groupId), cancellationToken);
            await hubContext.Clients.Users(recipients).SendAsync(
                "ConversationChanged", new { groupId }, cancellationToken);
        }
        catch (Exception)
        {
            logger.LogWarning("Travel group rename notification could not be delivered after persistence.");
        }

        return Ok(result.Value);
    }

    [HttpPost("{groupId:long}/dissolve")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Dissolve(long groupId, CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue) return Unauthorized();

        var result = await Sender.Send(new DissolveTravelGroupCommand(
            groupId, currentUserService.UserId.Value), cancellationToken);
        // The handler explicitly rejects dissolution until history access has a safe lifecycle.
        return HandleFailure(result);
    }

    [HttpDelete("{groupId}/members/{memberUserId}")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(RemoveGroupMemberResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveMember(
        string groupId,
        string memberUserId,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (!long.TryParse(groupId, out var parsedGroupId) || parsedGroupId <= 0
            || !long.TryParse(memberUserId, out var parsedMemberUserId) || parsedMemberUserId <= 0
            || parsedMemberUserId == currentUserService.UserId.Value
            || !Guid.TryParse(idempotencyKey, out var key)
            || key == Guid.Empty)
        {
            return Problem(
                title: "Positive group/member IDs, a different member, and a valid Idempotency-Key are required.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await Sender.Send(new RemoveGroupMemberCommand(
            parsedGroupId, parsedMemberUserId, currentUserService.UserId.Value, key), cancellationToken);
        if (result.IsFailure)
        {
            return HandleFailure(result);
        }

        await NotifyMembershipChangedAsync(parsedGroupId, parsedMemberUserId);
        return Ok(result.Value);
    }

    [HttpPost("{groupId:long}/leave")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(LeaveTravelGroupResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Leave(
        long groupId,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (groupId <= 0
            || !Guid.TryParse(idempotencyKey, out var parsedIdempotencyKey)
            || parsedIdempotencyKey == Guid.Empty)
        {
            return Problem(
                title: "A positive group ID and valid Idempotency-Key header are required.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var actorUserId = currentUserService.UserId.Value;
        var result = await Sender.Send(
            new LeaveTravelGroupCommand(groupId, actorUserId, parsedIdempotencyKey),
            cancellationToken);
        if (result.IsFailure)
        {
            return HandleFailure(result);
        }

        await NotifyMembershipChangedAsync(groupId, actorUserId);
        return Ok(result.Value);
    }

    [HttpGet("{groupId:long}/members")]
    [Authorize(Roles = $"{nameof(UserRole.Traveler)},{nameof(UserRole.TourOperator)}")]
    [ProducesResponseType(typeof(GetTravelGroupMembersResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetMembers(long groupId, CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetTravelGroupMembersQuery(groupId, currentUserService.UserId.Value),
            cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(CreateTravelGroupResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateTravelGroupRequest request,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (!Guid.TryParse(idempotencyKey, out var parsedIdempotencyKey)
            || parsedIdempotencyKey == Guid.Empty)
        {
            return Problem(
                title: "A valid Idempotency-Key header is required.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var command = new CreateTravelGroupCommand(
            request.ItineraryId,
            request.GroupName,
            currentUserService.UserId.Value,
            parsedIdempotencyKey,
            request.MemberUserIds);

        var result = await Sender.Send(command, cancellationToken);
        if (result.IsFailure)
        {
            return HandleFailure(result);
        }

        try
        {
            var recipients = await Sender.Send(
                new GetGroupChatRecipientsQuery(result.Value.GroupId),
                cancellationToken);
            await hubContext.Clients.Users(recipients).SendAsync(
                "ConversationChanged", new { groupId = result.Value.GroupId }, cancellationToken);
        }
        catch (Exception)
        {
            logger.LogWarning("Travel group creation notification could not be delivered after persistence.");
        }

        return StatusCode(StatusCodes.Status201Created, result.Value);
    }

    [HttpPost("join")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(JoinTravelGroupResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Join(
        [FromBody] JoinTravelGroupRequest request,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (!Guid.TryParse(idempotencyKey, out var parsedIdempotencyKey)
            || parsedIdempotencyKey == Guid.Empty)
        {
            return Problem(
                title: "A valid Idempotency-Key header is required.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var command = new JoinTravelGroupCommand(
            request.InvitationCode,
            currentUserService.UserId.Value,
            parsedIdempotencyKey);

        var result = await Sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : HandleFailure(result);
    }

    [HttpPost("{groupId:long}/invitation")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(GetGroupInvitationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> GetOrCreateInvitation(
        long groupId,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken cancellationToken) =>
        SendInvitationCommandAsync(
            groupId,
            idempotencyKey,
            (currentUserId, key) => new GetOrCreateGroupInvitationCommand(groupId, currentUserId, key),
            cancellationToken);

    [HttpPost("{groupId:long}/invitation/regenerate")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(GetGroupInvitationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<IActionResult> RegenerateInvitation(
        long groupId,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CancellationToken cancellationToken) =>
        SendInvitationCommandAsync(
            groupId,
            idempotencyKey,
            (currentUserId, key) => new RegenerateGroupInvitationCommand(groupId, currentUserId, key),
            cancellationToken);

    private async Task<IActionResult> SendInvitationCommandAsync(
        long groupId,
        string idempotencyKey,
        Func<long, Guid, IRequest<TripMate.Application.Common.Models.Result<GetGroupInvitationResponse>>> createCommand,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (!Guid.TryParse(idempotencyKey, out var parsedIdempotencyKey)
            || parsedIdempotencyKey == Guid.Empty)
        {
            return Problem(
                title: "A valid Idempotency-Key header is required.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await Sender.Send(createCommand(currentUserService.UserId.Value, parsedIdempotencyKey), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    private async Task NotifyMembershipChangedAsync(long groupId, long departedUserId)
    {
        try
        {
            var recipients = await Sender.Send(new GetGroupChatRecipientsQuery(groupId), CancellationToken.None);
            var userIds = recipients
                .Append(departedUserId.ToString(CultureInfo.InvariantCulture))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var payload = new { groupId };
            var clients = hubContext.Clients.Users(userIds);
            await clients.SendAsync("ConversationChanged", payload, CancellationToken.None);
            await clients.SendAsync("MembershipChanged", payload, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Travel group membership notification could not be delivered after persistence for group {GroupId}.",
                groupId);
        }
    }
}