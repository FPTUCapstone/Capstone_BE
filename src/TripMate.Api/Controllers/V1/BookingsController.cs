using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Api.Controllers.V1.Requests;
using TripMate.Application.Features.Bookings.Cancel;
using TripMate.Application.Features.Bookings.Preview;
using TripMate.Application.Features.Bookings.Refunds;
using TripMate.Application.Features.Traveler.Bookings.Participants;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

[ApiController]
[Authorize(Policy = global::TripMate.Api.Authorization.OperatorContractWorkspacePolicies.Workspace)]
[Authorize(Roles = nameof(UserRole.Traveler) + "," + nameof(UserRole.TourOperator))]
[Route("api/v1/bookings")]
public sealed class BookingsController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet("{bookingId:long}/refund")]
    [ProducesResponseType(typeof(BookingRefundProgressResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRefundProgress(long bookingId, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetBookingRefundProgressQuery(bookingId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>Participants of the Traveler's own booking, with edit availability.</summary>
    [HttpGet("{bookingId:long}/participants")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(MyBookingParticipantsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetParticipants(long bookingId, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetMyBookingParticipantsQuery(bookingId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    /// <summary>Corrects the details of one participant before departure.</summary>
    [HttpPut("{bookingId:long}/participants/{participantId:long}")]
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [ProducesResponseType(typeof(MyBookingParticipantDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateParticipant(long bookingId, long participantId,
        [FromBody] UpdateBookingParticipantRequest request, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new UpdateBookingParticipantCommand(bookingId, participantId,
            request.FullName ?? string.Empty, request.PhoneNumber, request.Email, request.IdDocumentType,
            request.IdDocumentNumber, request.Nationality), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpGet("{bookingId:long}/cancellation-preview")]
    [ProducesResponseType(typeof(BookingCancellationPreviewResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetCancellationPreview(long bookingId,
        [FromQuery] long[]? participantIds, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetBookingCancellationPreviewQuery(bookingId,
            participantIds is { Length: > 0 } ? participantIds : null), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPost("{bookingId:long}/cancellation")]
    [ProducesResponseType(typeof(CancelBookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Cancel(
        long bookingId,
        [FromBody] CancelBookingRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(idempotencyKey, out var parsedKey) || parsedKey == Guid.Empty)
        {
            return Problem(title: "A valid Idempotency-Key header is required.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await Sender.Send(new CancelBookingCommand(bookingId, parsedKey,
            request?.ReasonCategory, request?.ReasonDetail, request?.Confirmed ?? false,
            request?.ParticipantIds), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}