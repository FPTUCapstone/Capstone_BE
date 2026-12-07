using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Features.Traveler.Invoices.Common;
using TripMate.Application.Features.Traveler.Invoices.Email;
using TripMate.Application.Features.Traveler.Invoices.Get;
using TripMate.Application.Features.Traveler.Invoices.Pdf;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

/// <summary>
/// Traveler payment invoice report endpoints: canonical JSON invoice detail,
/// downloadable Vietnamese Unicode PDF invoice, and email resend with PDF attachment.
/// </summary>
[Authorize(Roles = nameof(UserRole.Traveler))]
[Route("api/v1/traveler")]
public sealed class TravelerInvoicesController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet("bookings/{bookingId:long}/invoice")]
    [ProducesResponseType(typeof(BookingInvoiceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetBookingInvoice(
        long bookingId,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetBookingInvoiceQuery(bookingId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("bookings/{bookingId:long}/invoice/pdf")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DownloadBookingInvoicePdf(
        long bookingId,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetBookingInvoicePdfQuery(bookingId), cancellationToken);
        if (!result.IsSuccess)
            return HandleFailure(result);

        var file = result.Value;
        Response.Headers.CacheControl = "private, no-store";
        return File(file.Bytes, file.ContentType, file.FileName);
    }

    [HttpPost("bookings/{bookingId:long}/invoice/email")]
    [ProducesResponseType(typeof(ResendBookingInvoiceEmailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ResendBookingInvoiceEmail(
        long bookingId,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new ResendBookingInvoiceEmailCommand(bookingId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}
