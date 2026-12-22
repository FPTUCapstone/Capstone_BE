using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

using TripMate.Api.Common;
using TripMate.Api.Controllers.V1.Requests;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Itineraries.Accept;
using TripMate.Application.Features.Itineraries.AdjustItems;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.Delete;
using TripMate.Application.Features.Itineraries.FillPrompt;
using TripMate.Application.Features.Itineraries.GetDetail;
using TripMate.Application.Features.Itineraries.List;
using TripMate.Application.Features.Itineraries.PreTripCheck;
using TripMate.Application.Features.Itineraries.Regenerate;
using TripMate.Application.Features.Itineraries.Suggestions;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.Navigation.Start;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[Authorize(Roles = nameof(UserRole.Traveler))]
[Route("api/v1/itineraries")]
public sealed class ItinerariesController(
    ISender sender,
    ICurrentUserService currentUserService) : ApiControllerBase(sender)
{
    [HttpGet]
    [ProducesResponseType(typeof(ItinerarySummaryPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = ListMyItinerariesQuery.DefaultPageSize,
        [FromQuery] string? sort = null,
        [FromQuery] bool groupTrips = false,
        CancellationToken cancellationToken = default)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new ListMyItinerariesQuery(currentUserService.UserId.Value, page, pageSize, sort, groupTrips),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("{itineraryId:long}")]
    [ProducesResponseType(typeof(ItineraryDetailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(
        long itineraryId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetItineraryDetailQuery(itineraryId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// One list of what to bring for the day, from the weather forecast. <c>weatherTips</c> is <c>null</c> when the
    /// forecast is not available for every visit stop (too far ahead, service off or failing): hide the block then.
    /// </summary>
    [HttpGet("{itineraryId:long}/weather-tips")]
    [ProducesResponseType(typeof(ItineraryWeatherTipsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetWeatherTips(
        long itineraryId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetItineraryWeatherTipsQuery(itineraryId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// TM-234: weather and closure risks of the current version, computed now. <c>stops</c> lists only flagged
    /// stops; <c>weatherAvailable</c> is <c>false</c> when the forecast could not be used (closures are still
    /// checked). A finished, non-Active or booked-tour itinerary answers <c>date: null</c> with empty lists.
    /// </summary>
    [HttpGet("{itineraryId:long}/pre-trip-check")]
    [ProducesResponseType(typeof(ItineraryPreTripCheckDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPreTripCheck(
        long itineraryId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetItineraryPreTripCheckQuery(itineraryId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPost("{itineraryId:long}/navigation-sessions")]
    [ProducesResponseType(typeof(NavigationSessionResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(NavigationStartConflictProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> StartNavigation(
        long itineraryId,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] Guid idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new StartNavigationSessionCommand(
                itineraryId,
                currentUserService.UserId.Value,
                idempotencyKey),
            cancellationToken);
        if (result.IsFailure)
        {
            return HandleFailure(result);
        }

        var location = $"/api/v1/navigation-sessions/{result.Value.SessionId}";
        return Created(location, result.Value);
    }

    [HttpPost("{itineraryId:long}/accept")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Accept(
        long itineraryId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new AcceptItineraryCommand(itineraryId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// The owner deletes a draft with every version of it. 422 when it is past the draft stage or a trip, booking,
    /// group, review or pre-trip check points at it.
    /// </summary>
    [HttpDelete("{itineraryId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> DeleteDraft(
        long itineraryId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new DeleteDraftItineraryCommand(itineraryId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? NoContent() : HandleFailure(result);
    }

    [HttpPost("{itineraryId:long}/regenerate")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Regenerate(
        long itineraryId,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] Guid idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new RegenerateItineraryCommand(
                itineraryId,
                currentUserService.UserId.Value,
                idempotencyKey),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// Restaurants to add (<c>kind=Food&amp;afterItemId=</c>), same-category places to swap in
    /// (<c>kind=Replace&amp;replaceItemId=</c>), or opt-in corridor places to fill spare draft time
    /// (<c>kind=Fill</c>), each checked against the itinerary before it is shown.
    /// With <c>kind=Replace&amp;indoorOnly=true</c> (TM-234) the places are reviewed Indoor attractions of any category.
    /// </summary>
    [HttpGet("{itineraryId:long}/suggestions")]
    [ProducesResponseType(typeof(ItinerarySuggestionsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> GetSuggestions(
        long itineraryId,
        [FromQuery] string kind,
        [FromQuery] long? afterItemId,
        [FromQuery] long? replaceItemId,
        [FromQuery] bool indoorOnly = false,
        CancellationToken cancellationToken = default)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetItinerarySuggestionsQuery(
                itineraryId,
                currentUserService.UserId.Value,
                kind,
                afterItemId,
                replaceItemId,
                indoorOnly),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>
    /// UC-10 fill prompt: the traveler answered the spare-time prompt ("Add" or "No"), so <c>kind=Fill</c> offers no
    /// place for this draft again, on any device, until an edit frees time or the draft is regenerated.
    /// </summary>
    [HttpPost("{itineraryId:long}/fill-prompt/close")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> CloseFillPrompt(
        long itineraryId,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new CloseFillPromptCommand(itineraryId, currentUserService.UserId.Value),
            cancellationToken);
        return result.IsSuccess ? NoContent() : HandleFailure(result);
    }

    [HttpPut("{itineraryId:long}/items")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> AdjustItems(
        long itineraryId,
        [FromBody] AdjustItineraryItemsRequest request,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] Guid idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (request.Stops is not null && request.OrderedVisitPoiIds is not null)
        {
            ModelState.AddModelError(nameof(request.Stops), "Send either stops or orderedVisitPoiIds, not both.");
            return ValidationProblem(ModelState);
        }

        if (request.RemovedStops?.Any(stop => stop is null) == true)
        {
            ModelState.AddModelError(nameof(request.RemovedStops), "A removed stop cannot be null.");
            return ValidationProblem(ModelState);
        }

        var result = await Sender.Send(
            new AdjustItineraryItemsCommand(
                itineraryId,
                currentUserService.UserId.Value,
                idempotencyKey,
                request.Stops?.Select(stop => stop.PoiId).ToArray() ?? request.OrderedVisitPoiIds ?? [],
                request.Stops?.Select(stop => new ItineraryStop(stop.PoiId, stop.TransportModeToNext, stop.StayMinutes)).ToArray(),
                request.RemovedStops?.Select(stop => new RemovedItineraryStop(stop.PoiId, stop.Reason)).ToArray(),
                request.RequireCurrentVersion),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}