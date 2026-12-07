using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Features.Operator.CheckIn.Common;
using TripMate.Application.Features.Operator.CheckIn.Departures;
using TripMate.Application.Features.Operator.CheckIn.Presence;
using TripMate.Application.Features.Operator.CheckIn.Progress;
using TripMate.Application.Features.Operator.CheckIn.Scan;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

/// <summary>
/// UC-43 Check In Traveler by QR Code (Mobile Screen #88).
/// Provides QR/manual check-in, real-time departure boarding progress, and departure schedule overview.
/// </summary>
[Authorize(Policy = global::TripMate.Api.Authorization.OperatorContractWorkspacePolicies.Workspace)]
[Authorize(Roles = nameof(UserRole.TourOperator))]
[Route("api/v1/operator/check-in")]
public sealed class OperatorCheckInController(ISender sender) : ApiControllerBase(sender)
{
    /// <summary>
    /// Scans a traveler's e-ticket QR code or processes manual booking/ticket code entry (UC-43).
    /// </summary>
    [HttpPost("scan")]
    [ProducesResponseType(typeof(CheckInResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Scan(
        [FromBody] CheckInTravelerCommand command,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(command, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// Returns dynamic boarding progress (checked-in vs total confirmed participants) for a departure (D1).
    /// </summary>
    [HttpGet("schedules/{scheduleId:long}/progress")]
    [ProducesResponseType(typeof(DepartureProgressDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProgress(
        long scheduleId,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetDepartureCheckInProgressQuery(scheduleId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// Returns the signed-in tour operator's departures for today (or a specified target date).
    /// </summary>
    [HttpGet("departures")]
    [ProducesResponseType(typeof(IReadOnlyList<OperatorDepartureSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetDepartures(
        [FromQuery] DateOnly? targetDate,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetOperatorTodayDeparturesQuery(targetDate), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// Marks or unmarks one named booking participant as physically present (UC-43 Option C).
    /// Requires the booking's e-ticket to already be scanned (Used); never issues a new QR code.
    /// </summary>
    [HttpPost("participants/{bookingParticipantId:long}/presence")]
    [ProducesResponseType(typeof(IReadOnlyList<ParticipantPresenceDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> MarkParticipantPresence(
        long bookingParticipantId,
        [FromBody] MarkParticipantPresenceRequest request,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(
            new MarkParticipantPresenceCommand(bookingParticipantId, request.Present), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// Re-opens a scanned ticket's presence checklist (UC-43 Option C) without requiring another scan.
    /// </summary>
    [HttpGet("tickets/{ticketCode}/participants")]
    [ProducesResponseType(typeof(IReadOnlyList<ParticipantPresenceDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetParticipantChecklist(
        string ticketCode,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetParticipantChecklistQuery(ticketCode), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}

/// <summary>Request body for <see cref="OperatorCheckInController.MarkParticipantPresence"/>.</summary>
public sealed record MarkParticipantPresenceRequest(bool Present);