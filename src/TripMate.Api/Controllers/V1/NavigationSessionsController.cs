using System.ComponentModel.DataAnnotations;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

using TripMate.Api.Common;
using TripMate.Api.Controllers.V1.Requests;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.Navigation.Complete;
using TripMate.Application.Features.Navigation.Depart;
using TripMate.Application.Features.Navigation.Get;
using TripMate.Application.Features.Navigation.Reach;
using TripMate.Application.Features.Navigation.Skip;
using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.OfflineSync.Conflicts;
using TripMate.Application.Features.OfflineSync.Submit;
using TripMate.Application.Features.Rerouting.Accept;
using TripMate.Application.Features.Rerouting.Common;
using TripMate.Application.Features.Rerouting.Get;
using TripMate.Application.Features.Rerouting.Reject;
using TripMate.Application.Features.TripAlerts.Acknowledge;
using TripMate.Application.Features.TripAlerts.Common;
using TripMate.Application.Features.TripAlerts.List;
using TripMate.Application.Features.TripAlerts.ReportDeviation;
using TripMate.Application.Features.TripAlerts.WeatherAdvisories;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[ApiController]
[Authorize(Roles = nameof(UserRole.Traveler))]
[Route("api/v1/navigation-sessions")]
public sealed class NavigationSessionsController(
    ISender sender,
    ICurrentUserService currentUserService) : ApiControllerBase(sender)
{
    [HttpGet("{sessionId:long}/weather-advisories")]
    [ProducesResponseType(typeof(IReadOnlyCollection<WeatherAdvisoryResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetWeatherAdvisories(
        long sessionId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetWeatherAdvisoriesQuery(sessionId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("{sessionId:long}/alerts")]
    [ProducesResponseType(typeof(IReadOnlyCollection<TripAlertResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListAlerts(long sessionId, CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new ListTripAlertsQuery(sessionId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPut("{sessionId:long}/alerts/{incidentId:long}/acknowledgement")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AcknowledgeAlert(
        long sessionId,
        long incidentId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new AcknowledgeTripAlertCommand(
                sessionId,
                incidentId,
                currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? NoContent() : HandleFailure(result);
    }

    [HttpPost("{sessionId:long}/deviations")]
    [ProducesResponseType(typeof(TripAlertResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ReportDeviation(
        long sessionId,
        [FromBody, Required] ReportDeviationRequest request,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new ReportDeviationCommand(
                sessionId,
                currentUserService.UserId.Value,
                request.EventId,
                request.ObservedAtUtc,
                request.TargetItemId),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>UC-15: the Re-routing Suggestion screen (current plan, proposed plan, reason and differences).</summary>
    [HttpGet("{sessionId:long}/rerouting-proposals/{proposalId:long}")]
    [ProducesResponseType(typeof(ReroutingProposalDetailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetReroutingProposal(
        long sessionId,
        long proposalId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetReroutingProposalQuery(sessionId, proposalId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>UC-15 Accept Re-routing: replaces the remaining plan with a new itinerary version. Idempotent: a replay returns the session again.</summary>
    [HttpPut("{sessionId:long}/rerouting-proposals/{proposalId:long}/acceptance")]
    [ProducesResponseType(typeof(NavigationSessionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> AcceptReroutingProposal(
        long sessionId,
        long proposalId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new AcceptReroutingProposalCommand(sessionId, proposalId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>UC-15 Keep Current Route: closes the proposal as Rejected; the itinerary and the session do not change.</summary>
    [HttpPut("{sessionId:long}/rerouting-proposals/{proposalId:long}/rejection")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> RejectReroutingProposal(
        long sessionId,
        long proposalId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new RejectReroutingProposalCommand(sessionId, proposalId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? NoContent() : HandleFailure(result);
    }

    [HttpGet("{sessionId:long}")]
    [ProducesResponseType(typeof(NavigationSessionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Get(long sessionId, CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetNavigationSessionQuery(sessionId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyCollection<NavigationSessionResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> List([FromQuery] string? state, CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new ListNavigationSessionsQuery(currentUserService.UserId.Value, state),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPut("{sessionId:long}/reached-items/{itemId:long}")]
    [ProducesResponseType(typeof(NavigationSessionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Reach(
        long sessionId,
        long itemId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NavigationProgressRequest? request,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new ReachNavigationItemCommand(
                sessionId,
                itemId,
                currentUserService.UserId.Value,
                request?.OccurredAtUtc),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPut("{sessionId:long}/skipped-items/{itemId:long}")]
    [ProducesResponseType(typeof(NavigationSessionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Skip(
        long sessionId,
        long itemId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NavigationProgressRequest? request,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new SkipNavigationItemCommand(
                sessionId,
                itemId,
                currentUserService.UserId.Value,
                request?.OccurredAtUtc),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPut("{sessionId:long}/state")]
    [ProducesResponseType(typeof(NavigationSessionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Depart(
        long sessionId,
        [FromBody, Required] DepartNavigationSessionRequest request,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new DepartNavigationSessionCommand(
                sessionId,
                currentUserService.UserId.Value,
                request.State,
                request.OccurredAtUtc),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPut("{sessionId:long}/completion")]
    [ProducesResponseType(typeof(NavigationSessionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Complete(long sessionId, CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new CompleteNavigationSessionCommand(sessionId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// UC-70: uploads the records captured while the device was offline. Each record is applied, replayed,
    /// kept as a conflict (the server value prevails) or rejected, and the response says which, record by record.
    /// Re-sending the same batch or records is safe.
    /// </summary>
    [HttpPost("{sessionId:long}/offline-sync")]
    [ProducesResponseType(typeof(OfflineSyncResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> SubmitOfflineSync(
        long sessionId,
        [FromBody, Required] OfflineSyncRequest request,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new SubmitOfflineSyncCommand(
                sessionId,
                currentUserService.UserId.Value,
                request.BatchId,
                request.DeviceId,
                request.Records?
                    .Select(record => new OfflineSyncRecordInput(
                        record.ClientRecordId,
                        record.Type,
                        record.CapturedAtUtc,
                        record.LocalVersion,
                        record.ItemId,
                        record.Latitude,
                        record.Longitude,
                        record.NoteText,
                        record.PhotoRef))
                    .ToArray()),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>UC-70: the conflicts a synchronization resolved with the server value, for the Traveler to review.</summary>
    [HttpGet("{sessionId:long}/offline-sync/conflicts")]
    [ProducesResponseType(typeof(IReadOnlyList<OfflineSyncConflictEntry>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ListOfflineSyncConflicts(
        long sessionId,
        [FromQuery] bool includeAcknowledged,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new ListOfflineSyncConflictsQuery(sessionId, currentUserService.UserId.Value, includeAcknowledged),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>UC-70: marks one conflict as reviewed. Idempotent; returns 204 like the alert acknowledgement.</summary>
    [HttpPut("{sessionId:long}/offline-sync/conflicts/{conflictId:long}/acknowledgement")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> AcknowledgeOfflineSyncConflict(
        long sessionId,
        long conflictId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new AcknowledgeOfflineSyncConflictCommand(sessionId, conflictId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? NoContent() : HandleFailure(result);
    }
}