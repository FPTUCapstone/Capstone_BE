using MediatR;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Update;

namespace TripMate.Api.Controllers.V1;

[Route("api/v1/admin/pois")]
public sealed class PoiUpdateController(ISender sender, ILogger<PoiUpdateController> logger)
    : ApiControllerBase(sender)
{
    [HttpPut("{id:long}")]
    [TypeFilter(typeof(ManagedPoiAuthorizationFilter))]
    [ProducesResponseType(typeof(UpdatePoiResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Put(
        [FromRoute] long id,
        [FromBody] UpdatePoiCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            // The route id is authoritative; the body carries no id.
            var result = await Sender.Send(command with { PoiId = id }, cancellationToken);
            return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && (exception is SqlException
                || exception is DbUpdateException { InnerException: SqlException }))
        {
            logger.LogWarning(exception, "POI {PoiId} update could not complete in SQL Server.", id);
            return Problem(
                title: PoiDeactivationErrors.Msg127Message,
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?> { ["errorCode"] = PoiDeactivationErrors.Unavailable });
        }
    }
}