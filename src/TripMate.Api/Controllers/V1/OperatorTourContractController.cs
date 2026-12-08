using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Application.Features.Operator.Tours.Contracts;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[Authorize(Policy = OperatorContractWorkspacePolicies.Workspace)]
[Authorize(Roles = nameof(UserRole.TourOperator))]
[Route("api/v1/operator/traveler-contract")]
public sealed class OperatorTourContractController(ISender sender) : ApiControllerBase(sender)
{
    private const int MaxRequestBytes = TourContractRequests.MaxPdfBytes + 64 * 1024;

    [HttpPut]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    public async Task<IActionResult> Upload(
        [FromForm] IFormFile file, CancellationToken cancellationToken)
    {
        if (file.Length is <= 0 or > TourContractRequests.MaxPdfBytes)
            return BadRequest(new ProblemDetails { Title = "Upload a PDF up to 5 MB." });

        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, cancellationToken);
        var result = await Sender.Send(new UploadTourContractCommand(buffer.ToArray(), file.FileName), cancellationToken);
        return result.IsSuccess ? Ok(new { versionId = result.Value }) : HandleFailure(result);
    }

    [HttpGet("versions")]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "private, no-store";
        var result = await Sender.Send(new ListTourContractsQuery(), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet]
    [HttpGet("versions/{versionId:long}/pdf")]
    public async Task<IActionResult> Download(long? versionId, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetTourContractPdfQuery(versionId), cancellationToken);
        if (!result.IsSuccess)
            return HandleFailure(result);

        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value, "application/pdf", TourContractRequests.FileName);
    }
}