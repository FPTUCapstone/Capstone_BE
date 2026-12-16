using MediatR;

using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Application.Features.PointsOfInterest.Guide;

namespace TripMate.Api.Controllers.V1;

[Route("api/v1/admin/pois/{id:long}/guide")]
[TypeFilter(typeof(ManagedPoiAuthorizationFilter))]
public sealed class PoiGuideController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet]
    public Task<IActionResult> Get(long id, CancellationToken ct) =>
        Run(new GetPoiGuideQuery(id), ct);

    [HttpPut]
    [RequestSizeLimit(131072)]
    public Task<IActionResult> Save(long id, [FromBody] SaveGuideBody body, CancellationToken ct) =>
        Run(new PoiGuideCommand(id, GuideAction.Save, body.ExpectedUpdatedAtUtc, body.ExpectedVersion,
            Payload: body.Payload, Evidence: body.Evidence), ct);

    [HttpPost("{revisionId:long}/publish")]
    public Task<IActionResult> Publish(long id, long revisionId, [FromBody] GuideVersion body, CancellationToken ct) =>
        Run(new PoiGuideCommand(id, GuideAction.Publish, body.ExpectedUpdatedAtUtc, body.ExpectedVersion, revisionId), ct);

    [HttpPost("{revisionId:long}/restore")]
    public Task<IActionResult> Restore(long id, long revisionId, [FromBody] GuideVersion body, CancellationToken ct) =>
        Run(new PoiGuideCommand(id, GuideAction.Restore, body.ExpectedUpdatedAtUtc, body.ExpectedVersion, revisionId), ct);

    private async Task<IActionResult> Run(IPoiGuideRequest request, CancellationToken ct)
    {
        var result = await Sender.Send<TripMate.Application.Common.Models.Result<GuideState>>(request, ct);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}

public sealed record GuideVersion(DateTimeOffset ExpectedUpdatedAtUtc, string? ExpectedVersion);
public sealed record SaveGuideBody(DateTimeOffset ExpectedUpdatedAtUtc, string? ExpectedVersion,
    PoiGuidePayload? Payload, PoiGuideSource[]? Evidence);