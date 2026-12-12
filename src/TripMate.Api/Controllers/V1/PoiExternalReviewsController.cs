using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using TripMate.Api.Common;
using TripMate.Application.Features.PointsOfInterest.ExternalReviews;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

/// <summary>
/// Tripadvisor rating, recent reviews and on-demand translation of a POI. Reading is public like the POI
/// detail page: the shared Tripadvisor quota is protected by the per-location cache, the daily call
/// budget (an exhausted budget returns an empty block) and a per-address rate limit. Translation spends
/// a separate paid quota and stays with signed-in travelers. Clients load this after the page renders.
/// </summary>
[Route("api/v1/pois/{poiId:long}/external-reviews")]
public sealed class PoiExternalReviewsController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet]
    [AllowAnonymous]
    [EnableRateLimiting(PublicExternalReviewsRateLimiter.PolicyName)]
    [ProducesResponseType(typeof(PoiExternalReviewsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Get(
        long poiId,
        [FromQuery] int size = GetPoiExternalReviewsQuery.DefaultSize,
        CancellationToken cancellationToken = default)
    {
        // Terra API Master Terms 3.4.3(c): Tripadvisor content must not be indexable by search engines.
        // The web robots.txt already disallows this path; the header also covers direct hits on the API host.
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        var result = await Sender.Send(new GetPoiExternalReviewsQuery(poiId, size), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("{reviewId:long}/translation")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(TranslatedExternalReviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Translate(
        long poiId,
        long reviewId,
        [FromQuery] string target = TranslateExternalReviewQuery.Vietnamese,
        CancellationToken cancellationToken = default)
    {
        var result = await Sender.Send(new TranslateExternalReviewQuery(poiId, reviewId, target), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}