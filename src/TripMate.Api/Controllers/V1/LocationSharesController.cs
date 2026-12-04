using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

using TripMate.Api.Realtime;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.ChatGroups;
using TripMate.Application.Features.DirectChat;
using TripMate.Application.Features.LocationShares;
using TripMate.Application.Features.TravelGroups.Chat;
using TripMate.Domain.Entities;

namespace TripMate.Api.Controllers.V1;

[ApiController]
[Authorize]
[Route("api/v1/messaging/location-shares")]
public sealed class LocationSharesController(
    ISender sender,
    ICurrentUserService user,
    IChatGroupNotifier chatGroups,
    IDirectChatNotifier direct,
    IHubContext<GroupChatHub> hub,
    IChatPushNotifier chatPush,
    ILogger<LocationSharesController> logger) : ControllerBase
{
    public sealed record ShareLocationRequest(
        string? ConversationKind,
        long ConversationId,
        decimal Latitude,
        decimal Longitude,
        Guid ClientRequestId);

    public sealed record UpdateSettingRequest(bool? Enabled);

    public sealed record PublishLocationRequest(decimal? Latitude, decimal? Longitude, string? SessionVersion);

    private IActionResult HandleFailure(Result result) => Problem(
        title: result.ErrorMessage,
        statusCode: result.ErrorCode switch
        {
            LocationShareErrors.NotFound => StatusCodes.Status404NotFound,
            LocationShareErrors.Forbidden => StatusCodes.Status403Forbidden,
            LocationShareErrors.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        });

    [HttpPost]
    [ProducesResponseType(typeof(LocationShareReceipt), StatusCodes.Status200OK)]
    public async Task<IActionResult> Share([FromBody] ShareLocationRequest request, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        var result = await sender.Send(
            new ShareLocation(
                actor,
                request.ConversationKind,
                request.ConversationId,
                request.Latitude,
                request.Longitude,
                request.ClientRequestId),
            ct);
        if (result.IsFailure) return HandleFailure(result);

        if (result.Value.Created)
        {
            var kind = request.ConversationKind!;
            try
            {
                switch (kind)
                {
                    case LocationShare.TravelGroup:
                        var recipients = await sender.Send(new GetGroupChatRecipientsQuery(request.ConversationId), ct);
                        await hub.Clients.Users(recipients).SendAsync("MessageReceived", result.Value.TravelMessage!, ct);
                        break;
                    case LocationShare.ChatGroup:
                        await chatGroups.NotifyAsync(request.ConversationId, true, ct);
                        break;
                    case LocationShare.Direct:
                        await direct.NotifyAsync(request.ConversationId, true, ct);
                        break;
                }
            }
            catch (Exception)
            {
                logger.LogWarning("Location share SignalR notification could not be delivered after persistence.");
            }

            await chatPush.NotifyNewMessageAsync(
                new ChatPushNotificationPayload(
                    kind,
                    request.ConversationId,
                    result.Value.Receipt.MessageId,
                    actor,
                    result.Value.SenderName,
                    result.Value.ConversationTitle,
                    LocationShare.MessagePrefix + result.Value.Receipt.ShareId.ToString("D"),
                    result.Value.RecipientUserIds),
                ct);
        }

        return Ok(result.Value.Receipt);
    }

    [HttpGet("{shareId:guid}")]
    [ProducesResponseType(typeof(LocationShareDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid shareId, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        var result = await sender.Send(new GetLocationShare(actor, shareId), ct);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("active")]
    [ProducesResponseType(typeof(ActiveLocationSessionsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Active(CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        var result = await sender.Send(new GetActiveLocationSessions(actor), ct);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("{conversationKind}/{conversationId:long}/setting")]
    [ProducesResponseType(typeof(ConversationLocationSettingDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSetting(string conversationKind, long conversationId, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        var result = await sender.Send(new GetConversationLocationSetting(actor, conversationKind, conversationId), ct);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPut("{conversationKind}/{conversationId:long}/setting")]
    [ProducesResponseType(typeof(ConversationLocationSettingDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateSetting(
        string conversationKind,
        long conversationId,
        [FromBody] UpdateSettingRequest request,
        CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        if (!request.Enabled.HasValue)
        {
            return Problem(title: "The enabled setting is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await sender.Send(
            new UpdateConversationLocationSetting(actor, conversationKind, conversationId, request.Enabled.Value),
            ct);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("{conversationKind}/{conversationId:long}/locations")]
    [ProducesResponseType(typeof(ConversationLocationsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLocations(string conversationKind, long conversationId, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        var result = await sender.Send(new GetConversationLocations(actor, conversationKind, conversationId), ct);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPut("{conversationKind}/{conversationId:long}/location")]
    [ProducesResponseType(typeof(ConversationLocationItemDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Publish(
        string conversationKind,
        long conversationId,
        [FromBody] PublishLocationRequest request,
        CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        if (!request.Latitude.HasValue || !request.Longitude.HasValue || string.IsNullOrWhiteSpace(request.SessionVersion))
        {
            return Problem(
                title: "Latitude, longitude and sessionVersion are required.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await sender.Send(
            new PublishConversationLocation(
                actor,
                conversationKind,
                conversationId,
                request.Latitude.Value,
                request.Longitude.Value,
                request.SessionVersion),
            ct);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpDelete("{conversationKind}/{conversationId:long}/location")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Clear(string conversationKind, long conversationId, CancellationToken ct)
    {
        if (user.UserId is not { } actor) return Unauthorized();
        var result = await sender.Send(new ClearConversationLocation(actor, conversationKind, conversationId), ct);
        return result.IsSuccess ? NoContent() : HandleFailure(result);
    }
}
