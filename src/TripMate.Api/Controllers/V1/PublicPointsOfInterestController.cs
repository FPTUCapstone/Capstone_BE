using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Application.Features.PointsOfInterest.Categories;
using TripMate.Application.Features.PointsOfInterest.Cities;
using TripMate.Application.Features.PointsOfInterest.Detail;
using TripMate.Application.Features.PointsOfInterest.Explore;

namespace TripMate.Api.Controllers.V1;

[AllowAnonymous]
[Route("api/v1/pois")]
public sealed class PublicPointsOfInterestController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet]
    [ProducesErrorResponseType(typeof(void))]
    [ProducesResponseType(typeof(PagedPoiResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Explore(
        [FromQuery] ExplorePoisQuery query,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : HandleFailure(result);
    }

    [HttpGet("categories")]
    [ProducesErrorResponseType(typeof(void))]
    [ProducesResponseType(typeof(IReadOnlyList<PoiCategorySummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetCategories(CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetPoiCategoriesQuery(), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("cities")]
    [ProducesErrorResponseType(typeof(void))]
    [ProducesResponseType(typeof(IReadOnlyList<PoiCityDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetCities(CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetPoiCitiesQuery(), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : HandleFailure(result);
    }

    [HttpGet("{id:long}/reviews")]
    [ProducesResponseType(typeof(PoiFeedbackDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Reviews(long id, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetPoiFeedbackQuery(id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("{id:long}/related")]
    [ProducesResponseType(typeof(PoiRelatedDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Related(long id, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetPoiRelatedQuery(id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("cities/nearby")]
    public async Task<IActionResult> GetNearbyCity(
        [FromQuery, BindRequired] decimal latitude,
        [FromQuery, BindRequired] decimal longitude,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetNearbyPoiCityQuery(latitude, longitude), cancellationToken);
        return result.IsSuccess ? new JsonResult(result.Value) : HandleFailure(result);
    }

    [HttpGet("{id}")]
    [ProducesErrorResponseType(typeof(void))]
    [ProducesResponseType(typeof(PoiDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorCodeProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetDetail(
        [FromRoute] long id,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetPoiDetailQuery(id), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : HandleFailure(result);
    }
}
