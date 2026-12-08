using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Features.CommercialServices.Detail;
using TripMate.Application.Features.CommercialServices.Explore;
using TripMate.Application.Features.CommercialServices.Nearby;

namespace TripMate.Api.Controllers.V1;

[AllowAnonymous]
[Route("api/v1/commercial-services")]
public sealed class PublicCommercialServicesController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet]
    [ProducesResponseType(typeof(PagedCommercialServiceResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Explore(
        [FromQuery] ExploreCommercialServicesQuery query,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : HandleFailure(result);
    }

    /// <summary>TM-231 spec §6 contract names for the caller's position.</summary>
    public const string NearbyLatitudeParameter = "lat";
    public const string NearbyLongitudeParameter = "lng";

    /// <summary>TM-231: services around a coordinate, nearest first. Coordinates are rounded and never echoed.</summary>
    [HttpGet("nearby")]
    [ProducesResponseType(typeof(NearbyCommercialServicePageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Nearby(
        [FromQuery(Name = NearbyLatitudeParameter)] decimal? latitude,
        [FromQuery(Name = NearbyLongitudeParameter)] decimal? longitude,
        [FromQuery] decimal? radiusKm,
        [FromQuery] string? category,
        CancellationToken cancellationToken,
        [FromQuery] int page = GetNearbyCommercialServicesQuery.DefaultPage,
        [FromQuery] int pageSize = GetNearbyCommercialServicesQuery.DefaultPageSize)
    {
        var query = new GetNearbyCommercialServicesQuery(latitude, longitude, radiusKm, category, page, pageSize);
        var result = await Sender.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : HandleFailure(result);
    }

    [HttpGet("{id}")]
    [ProducesResponseType(typeof(CommercialServiceDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetDetail(
        [FromRoute] long id,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(
            new GetCommercialServiceDetailQuery(id),
            cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : HandleFailure(result);
    }
}