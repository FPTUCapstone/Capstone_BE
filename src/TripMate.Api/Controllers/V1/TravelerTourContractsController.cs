using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Features.Traveler.Bookings.Contracts;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[Authorize(Roles = nameof(UserRole.Traveler))]
[Route("api/v1/traveler")]
public sealed class TravelerTourContractsController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet("tour-bookings/schedules/{scheduleId:long}/contract/{versionId:long}/pdf")]
    public async Task<IActionResult> Preview(long scheduleId, long versionId, CancellationToken ct) =>
        Pdf(await Sender.Send(new GetContractPreviewPdfQuery(scheduleId, versionId), ct));

    [HttpGet("bookings/{bookingId:long}/contract")]
    public async Task<IActionResult> Get(long bookingId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        var result = await Sender.Send(new GetAcceptedBookingContractQuery(bookingId), ct);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("bookings/{bookingId:long}/contract/pdf")]
    public async Task<IActionResult> Download(long bookingId, CancellationToken ct) =>
        Pdf(await Sender.Send(new GetAcceptedBookingContractPdfQuery(bookingId), ct));

    private IActionResult Pdf(TripMate.Application.Common.Models.Result<byte[]> result)
    {
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return result.IsSuccess ? File(result.Value, "application/pdf", "tour-contract.pdf") : HandleFailure(result);
    }
}