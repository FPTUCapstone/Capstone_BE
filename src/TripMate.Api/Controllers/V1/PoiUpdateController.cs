using System.Text.Json;

using MediatR;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Application.Features.PointsOfInterest.AdminDetail;
using TripMate.Application.Features.PointsOfInterest.Contact;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Update;
using TripMate.Application.Features.PointsOfInterest.VisitTips;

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

    /// <summary>Replaces the public phone and website of a POI; blank values clear them.</summary>
    [HttpPut("{id:long}/contact")]
    [TypeFilter(typeof(ManagedPoiAuthorizationFilter))]
    [ProducesResponseType(typeof(AdminPoiDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PutContact(
        [FromRoute] long id,
        [FromBody] UpdatePoiContactCommand command,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(command with { PoiId = id }, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>Replaces the practical visiting tips of a POI; blank text clears them.</summary>
    [HttpPut("{id:long}/visit-tips")]
    [TypeFilter(typeof(ManagedPoiAuthorizationFilter))]
    [ProducesResponseType(typeof(AdminPoiDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PutVisitTips(
        [FromRoute] long id,
        [FromBody] UpdatePoiVisitTipsCommand command,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(command with { PoiId = id }, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPut("{id:long}/with-photos")]
    [TypeFilter(typeof(ManagedPoiAuthorizationFilter))]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(22 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 22 * 1024 * 1024)]
    [ProducesResponseType(typeof(UpdatePoiResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> PutWithPhotos(
        [FromRoute] long id,
        [FromForm] string poi,
        [FromForm] List<IFormFile>? photos,
        [FromServices] IOptions<JsonOptions> jsonOptions,
        CancellationToken cancellationToken)
    {
        UpdatePoiCommand? command;
        try
        {
            command = JsonSerializer.Deserialize<UpdatePoiCommand>(poi, jsonOptions.Value.JsonSerializerOptions);
        }
        catch (JsonException)
        {
            command = null;
        }
        if (command is null)
            return BadRequest(new ProblemDetails { Title = "The POI form data is invalid." });

        var files = (photos ?? []).Select(photo => new PoiPhotoFile(
            photo.OpenReadStream(), photo.Length, photo.FileName, photo.ContentType)).ToArray();
        try
        {
            var update = command with { PoiId = id, Photos = files };
            var result = await Sender.Send(update, cancellationToken);
            return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && (exception is SqlException
                || exception is DbUpdateException { InnerException: SqlException }))
        {
            logger.LogWarning(exception, "POI {PoiId} update with photos could not complete in SQL Server.", id);
            return Problem(
                title: PoiDeactivationErrors.Msg127Message,
                statusCode: StatusCodes.Status503ServiceUnavailable,
                extensions: new Dictionary<string, object?> { ["errorCode"] = PoiDeactivationErrors.Unavailable });
        }
        finally
        {
            foreach (var file in files)
                await file.Content.DisposeAsync();
        }
    }
}