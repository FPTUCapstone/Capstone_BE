using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

using TripMate.Api.Common;
using TripMate.Api.Controllers.V1.Requests;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Application.Features.Scheduling.GetInput;
using TripMate.Application.Features.Scheduling.Preview;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[Authorize(Roles = nameof(UserRole.Traveler))]
[Route("api/v1/scheduling-requests")]
public sealed class SchedulingRequestsController(
    ISender sender,
    ICurrentUserService currentUserService) : ApiControllerBase(sender)
{
    [HttpPost]
    [ProducesResponseType(typeof(SchedulingResponseDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create(
        [FromBody] CreateSchedulingRequest request,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] Guid idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var command = ToCommand(currentUserService.UserId.Value, idempotencyKey, request);
        var result = await Sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : HandleFailure(result);
    }

    /// <summary>
    /// Whether the chosen places fit, and which changes make them fit. Takes the body of creating a trip, saves nothing
    /// and needs no <c>Idempotency-Key</c>.
    /// </summary>
    [HttpPost("preview")]
    [EnableRateLimiting(SchedulingPreviewRateLimiter.PolicyName)]
    [ProducesResponseType(typeof(PlanFeasibility), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Preview(
        [FromBody] CreateSchedulingRequest request,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new PreviewSchedulingRequestQuery(ToCommand(currentUserService.UserId.Value, Guid.NewGuid(), request)),
            cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>What the traveler entered for a plan, to plan it again. Only the traveler who asked for it.</summary>
    [HttpGet("{schedulingRequestId:long}")]
    [ProducesResponseType(typeof(SchedulingRequestInput), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetInput(long schedulingRequestId, CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetSchedulingRequestInputQuery(schedulingRequestId, currentUserService.UserId.Value),
            cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    private static CreateSchedulingRequestCommand ToCommand(
        long travelerUserId,
        Guid idempotencyKey,
        CreateSchedulingRequest request) =>
        new(
            travelerUserId,
            idempotencyKey,
            request.StartAt,
            request.TimeZoneId,
            request.StartLatitude,
            request.StartLongitude,
            request.ExplorationLatitude,
            request.ExplorationLongitude,
            request.EndPoiId,
            request.ReturnToStart,
            request.AvailableMinutes,
            request.TransportMode,
            request.SearchRadiusKm,
            request.BudgetVnd,
            request.MandatoryPoiIds,
            request.RestPreference,
            request.StartLocationName,
            request.AllowShorterVisits,
            request.LunchBreak);
}