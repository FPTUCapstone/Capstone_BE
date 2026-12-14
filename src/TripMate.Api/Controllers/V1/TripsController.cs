using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;

using TripMate.Api.Common;
using TripMate.Api.Controllers.V1.Requests;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Trips.Common;
using TripMate.Application.Features.Trips.Create;
using TripMate.Application.Features.Trips.Get;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

/// <summary>Trips of two to four days (UC-10). Every day is a normal itinerary.</summary>
[Authorize(Roles = nameof(UserRole.Traveler))]
[Route("api/v1/trips")]
public sealed class TripsController(
    ISender sender,
    ICurrentUserService currentUserService,
    IOptions<TripOptions> options) : ApiControllerBase(sender)
{
    [HttpPost]
    [ProducesResponseType(typeof(TripResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create(
        [FromBody] CreateTripRequest request,
        [BindRequired, FromHeader(Name = "Idempotency-Key")] Guid idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return NotFound();
        }

        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new CreateTripCommand(
                currentUserService.UserId.Value,
                idempotencyKey,
                request.Title,
                request.StartDate,
                request.Days,
                request.TimeZoneId,
                request.StartLatitude,
                request.StartLongitude,
                request.StartLocationName,
                request.ExplorationLatitude,
                request.ExplorationLongitude,
                request.SearchRadiusKm,
                request.EndPoiId,
                request.LodgingPoiId,
                request.TransportMode,
                request.BudgetVnd,
                request.MandatoryPoiIds,
                request.RestPreference,
                request.AllowShorterVisits,
                request.LunchBreak),
            cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : HandleFailure(result);
    }

    /// <summary>Reading stays available when the flag is off, so trips made earlier keep opening.</summary>
    [HttpGet("{tripId:long}")]
    [ProducesResponseType(typeof(TripResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(long tripId, CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return Unauthorized();
        }

        var result = await Sender.Send(
            new GetTripQuery(tripId, currentUserService.UserId.Value),
            cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}