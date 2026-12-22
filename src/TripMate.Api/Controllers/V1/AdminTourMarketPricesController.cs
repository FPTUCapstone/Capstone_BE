using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Authorization;
using TripMate.Api.Common;
using TripMate.Application.Features.Admin.Tours.MarketPrices;
using TripMate.Application.Features.Tours.MarketPrices;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[Authorize(Roles = $"{nameof(UserRole.Staff)},{nameof(UserRole.Administrator)}")]
[ForbiddenProblemDetails(
    TourMarketPriceErrorCodes.AccessRequired,
    "You do not have permission to manage tour market price references.")]
[Route("api/v1/admin/tours")]
public sealed class AdminTourMarketPricesController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet("market-prices")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(PagedAdminTourMarketPriceListDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListTours(
        [FromQuery] string? keyword,
        [FromQuery] bool onlyMissing = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await Sender.Send(
            new GetAdminTourMarketPriceListQuery(keyword, onlyMissing, page, pageSize),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("{tourId:long}/market-prices")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(AdminTourMarketPricesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTourMarketPrices(
        long tourId,
        CancellationToken cancellationToken = default)
    {
        var result = await Sender.Send(new GetAdminTourMarketPricesQuery(tourId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPost("{tourId:long}/market-prices")]
    [ProducesResponseType(typeof(AdminTourMarketPriceReferenceDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        long tourId,
        [FromBody] UpsertTourMarketPriceReferenceRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await Sender.Send(
            new CreateTourMarketPriceReferenceCommand(
                tourId,
                request.SourceName,
                request.ExternalTourTitle,
                request.ExternalUrl,
                request.PriceVnd,
                request.DurationDays,
                request.InclusionsSummary,
                request.Notes,
                request.ObservedAtUtc,
                request.IsActive ?? true),
            cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : HandleFailure(result);
    }

    [HttpPut("{tourId:long}/market-prices/{referenceId:long}")]
    [ProducesResponseType(typeof(AdminTourMarketPriceReferenceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(
        long tourId,
        long referenceId,
        [FromBody] UpsertTourMarketPriceReferenceRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await Sender.Send(
            new UpdateTourMarketPriceReferenceCommand(
                tourId,
                referenceId,
                request.SourceName,
                request.ExternalTourTitle,
                request.ExternalUrl,
                request.PriceVnd,
                request.DurationDays,
                request.InclusionsSummary,
                request.Notes,
                request.ObservedAtUtc,
                request.IsActive ?? true),
            cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpDelete("{tourId:long}/market-prices/{referenceId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(
        long tourId,
        long referenceId,
        CancellationToken cancellationToken = default)
    {
        var result = await Sender.Send(
            new DeleteTourMarketPriceReferenceCommand(tourId, referenceId),
            cancellationToken);
        return result.IsSuccess ? NoContent() : HandleFailure(result);
    }
}

public sealed record UpsertTourMarketPriceReferenceRequest(
    string SourceName,
    string ExternalTourTitle,
    string ExternalUrl,
    long PriceVnd,
    int DurationDays,
    string? InclusionsSummary,
    string? Notes,
    DateTimeOffset? ObservedAtUtc,
    bool? IsActive);