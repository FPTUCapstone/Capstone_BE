using System.Text.Json;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Application.Features.PointsOfInterest.Catalogue;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[ForbiddenProblemDetails(
    PoiErrorCodes.AdminAccessRequired,
    PoiErrorMessages.AdminAccessRequired)]
[Route("api/v1/admin/pois")]
public sealed class PointsOfInterestController(ISender sender) : ApiControllerBase(sender)
{
    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Staff))]
    [ProducesErrorResponseType(typeof(void))]
    [ProducesResponseType(typeof(PoiResponseDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(PossibleDuplicateProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Create(
        CreatePoiCommand command,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : HandleFailure(result);
    }

    [HttpPost("with-photos")]
    [Authorize(Roles = nameof(UserRole.Staff))]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(22 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 22 * 1024 * 1024)]
    [ProducesResponseType(typeof(PoiResponseDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateWithPhotos(
        [FromForm] string poi,
        [FromForm] List<IFormFile> photos,
        [FromServices] IOptions<JsonOptions> jsonOptions,
        CancellationToken cancellationToken)
    {
        CreatePoiCommand? command;
        try
        {
            command = JsonSerializer.Deserialize<CreatePoiCommand>(poi, jsonOptions.Value.JsonSerializerOptions);
        }
        catch (JsonException)
        {
            command = null;
        }
        if (command is null)
            return BadRequest(new ProblemDetails { Title = "The POI form data is invalid." });

        var files = photos.Select(photo => new PoiPhotoFile(
            photo.OpenReadStream(), photo.Length, photo.FileName, photo.ContentType)).ToArray();
        try
        {
            return await Create(command with { Photos = files }, cancellationToken);
        }
        finally
        {
            foreach (var file in files)
                await file.Content.DisposeAsync();
        }
    }

    // Reference data for the Create and Update POI forms: readable by both Staff and Administrator.
    [HttpGet("catalogue")]
    [Authorize(Roles = nameof(UserRole.Staff) + "," + nameof(UserRole.Administrator))]
    [ProducesErrorResponseType(typeof(void))]
    [ProducesResponseType(typeof(PoiCatalogueDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetCatalogue(CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetPoiCatalogueQuery(), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : HandleFailure(result);
    }
}