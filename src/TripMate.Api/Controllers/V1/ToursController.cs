using System.Globalization;

using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Api.Controllers.V1.Requests;
using TripMate.Application.Features.Tours.GetDetail;
using TripMate.Application.Features.Tours.MarketPrices;
using TripMate.Application.Features.Tours.Search;

namespace TripMate.Api.Controllers.V1;

[AllowAnonymous]
[Route("api/v1/tours")]
public sealed class ToursController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet]
    [ProducesErrorResponseType(typeof(void))]
    [ProducesResponseType(typeof(PagedToursResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Search(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        if (!TourSearchQueryParser.TryParse(Request.Query, ModelState, out var query))
        {
            return ValidationProblem(ModelState);
        }

        var result = await Sender.Send(query, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>UC-26: one publicly visible tour. A hidden or missing tour is an identical 404 (MSG65).</summary>
    [HttpGet("{tourId:long}")]
    [ProducesResponseType(typeof(TourDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetDetail(long tourId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var result = await Sender.Send(new GetTourDetailQuery(tourId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>External market price comparison for one publicly visible tour.</summary>
    [HttpGet("{tourId:long}/market-prices")]
    [ProducesResponseType(typeof(TourMarketComparisonDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetMarketPrices(long tourId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var result = await Sender.Send(new GetTourMarketPricesQuery(tourId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>Batch market price summaries for publicly visible tour cards (max 50 ids).</summary>
    [HttpGet("market-price-summaries")]
    [ProducesResponseType(typeof(TourMarketPriceSummariesResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetMarketPriceSummaries(
        [FromQuery] string? tourIds,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        List<long> parsedIds = [];
        if (!string.IsNullOrWhiteSpace(tourIds))
        {
            string[] tokens = tourIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length > GetTourMarketPriceSummariesQuery.MaxTourIds)
            {
                ModelState.AddModelError(
                    nameof(tourIds),
                    $"At most {GetTourMarketPriceSummariesQuery.MaxTourIds} tourIds may be requested at once.");
                return ValidationProblem(ModelState);
            }

            foreach (string token in tokens)
            {
                if (!long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) || id <= 0)
                {
                    ModelState.AddModelError(nameof(tourIds), $"Invalid tour id '{token}'.");
                    return ValidationProblem(ModelState);
                }

                parsedIds.Add(id);
            }
        }

        var result = await Sender.Send(new GetTourMarketPriceSummariesQuery(parsedIds), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}