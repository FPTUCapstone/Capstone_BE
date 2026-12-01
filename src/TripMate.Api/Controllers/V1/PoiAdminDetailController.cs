using MediatR;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Application.Features.PointsOfInterest.AdminDetail;
using TripMate.Application.Features.PointsOfInterest.Deactivate;

namespace TripMate.Api.Controllers.V1;

[Route("api/v1/admin/pois")]
public sealed class PoiAdminDetailController(ISender sender, ILogger<PoiAdminDetailController> logger)
    : ApiControllerBase(sender)
{
    [HttpGet("{id:long}")]
    [TypeFilter(typeof(ManagedPoiAuthorizationFilter))]
    [ProducesResponseType(typeof(AdminPoiDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Get(
        [FromRoute] long id,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await Sender.Send(new GetAdminPoiDetailQuery(id), cancellationToken);
            return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && (exception is SqlException
                || exception is DbUpdateException { InnerException: SqlException }))
        {
            logger.LogWarning(exception, "POI {PoiId} admin detail could not be read from SQL Server.", id);
            return Problem(
                title: PoiDeactivationErrors.Msg127Message,
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?> { ["errorCode"] = PoiDeactivationErrors.Unavailable });
        }
    }
}