using MediatR;

using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Application.Features.PointsOfInterest.OpeningExceptions;

namespace TripMate.Api.Controllers.V1;

/// <summary>Special days of a POI: closed all day or open with their own hours on one date (UC-52 batch D).</summary>
[Route("api/v1/admin/pois/{id:long}/opening-exceptions")]
public sealed class PoiOpeningExceptionsController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet]
    [TypeFilter(typeof(ManagedPoiAuthorizationFilter))]
    [ProducesResponseType(typeof(PoiOpeningExceptionListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List([FromRoute] long id, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new ListPoiOpeningExceptionsQuery(id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>Adds or replaces the special day of <paramref name="date"/> (yyyy-MM-dd, Vietnam calendar).</summary>
    [HttpPut("{date}")]
    [TypeFilter(typeof(ManagedPoiAuthorizationFilter))]
    [ProducesResponseType(typeof(PoiOpeningExceptionListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Put(
        [FromRoute] long id,
        [FromRoute] DateOnly date,
        [FromBody] UpsertPoiOpeningExceptionCommand command,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(command with { PoiId = id, Date = date }, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpDelete("{date}")]
    [TypeFilter(typeof(ManagedPoiAuthorizationFilter))]
    [ProducesResponseType(typeof(PoiOpeningExceptionListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(
        [FromRoute] long id,
        [FromRoute] DateOnly date,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new DeletePoiOpeningExceptionCommand(id, date), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}