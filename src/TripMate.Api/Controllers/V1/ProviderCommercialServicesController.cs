using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Management;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[Authorize(Roles = nameof(UserRole.ServiceProvider))]
public sealed class ProviderCommercialServicesController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet("api/v1/provider/profile")]
    public async Task<IActionResult> Profile(CancellationToken token) =>
        Respond(await Sender.Send(new GetProviderWorkspaceProfileQuery(), token));

    [HttpGet("api/v1/provider/commercial-services/manage")]
    public async Task<IActionResult> ListManaged(CancellationToken token) =>
        Respond(await Sender.Send(new ListProviderManagedServicesQuery(), token));

    [HttpPost("api/v1/provider/commercial-services")]
    public async Task<IActionResult> Create(
        [FromBody] SaveProviderCommercialServiceInput body,
        CancellationToken token)
    {
        var result = await Sender.Send(new CreateProviderCommercialServiceCommand(body), token);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : Failure(result);
    }

    [HttpPut("api/v1/provider/commercial-services/{serviceId:long:min(1)}")]
    public async Task<IActionResult> Update(
        long serviceId,
        [FromBody] SaveProviderCommercialServiceInput body,
        CancellationToken token) =>
        Respond(await Sender.Send(new UpdateProviderCommercialServiceCommand(serviceId, body), token));

    [HttpPost("api/v1/provider/commercial-services/{serviceId:long:min(1)}/cover-image")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 6 * 1024 * 1024)]
    public async Task<IActionResult> UploadCoverImage(
        long serviceId,
        IFormFile? file,
        CancellationToken token)
    {
        if (file is null || file.Length <= 0)
        {
            return Problem(
                title: "Vui lòng chọn tệp ảnh hợp lệ.",
                statusCode: StatusCodes.Status400BadRequest,
                extensions: new Dictionary<string, object?> { ["errorCode"] = ProviderServiceErrors.InvalidPhoto });
        }

        await using var stream = file.OpenReadStream();
        var result = await Sender.Send(
            new UploadProviderCommercialServiceCoverCommand(
                serviceId,
                new ProviderImageFile(stream, file.Length, file.FileName, file.ContentType)),
            token);
        return Respond(result);
    }

    private IActionResult Respond<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : Failure(result);

    private IActionResult Failure(Result result)
    {
        var status = result.ErrorCode switch
        {
            ProviderServiceErrors.Forbidden => StatusCodes.Status403Forbidden,
            ProviderServiceErrors.NotFound => StatusCodes.Status404NotFound,
            ProviderServiceErrors.CategoryNotSupported => StatusCodes.Status409Conflict,
            ProviderServiceErrors.PhotoStorageUnavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };

        return Problem(
            title: result.ErrorMessage,
            statusCode: status,
            extensions: new Dictionary<string, object?> { ["errorCode"] = result.ErrorCode });
    }
}
