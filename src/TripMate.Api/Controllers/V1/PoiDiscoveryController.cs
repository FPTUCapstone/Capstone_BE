using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[Authorize(Roles = nameof(UserRole.Traveler))]
[Route("api/v1/pois/discover")]
public sealed class PoiDiscoveryController(ISender sender, ICurrentUserService currentUserService)
    : ApiControllerBase(sender)
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(PagedPoiResponseDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Discover(
        [FromQuery] ExplorePoisQuery filters,
        [FromQuery] string feed = DiscoverPoisQuery.FeedPersonalized,
        [FromQuery] string? style = null,
        CancellationToken cancellationToken = default)
    {
        if (!currentUserService.UserId.HasValue) return Unauthorized();
        var result = await Sender.Send(
            new DiscoverPoisQuery(currentUserService.UserId.Value, filters, feed, style), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}