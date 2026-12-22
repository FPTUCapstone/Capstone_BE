using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.CommercialServices.PaymentPolicy;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

public sealed class CommercialServiceBookingController(ISender sender) : ApiControllerBase(sender)
{
    [Authorize(Roles = nameof(UserRole.Staff))]
    [HttpGet("api/v1/admin/service-ops")]
    public async Task<IActionResult> Cases(CancellationToken token, [FromQuery] int page = 1, [FromQuery] string? q = null) =>
        Respond(await Sender.Send(new ServiceOperations("admin", null, null, page, q), token));

    [Authorize]
    [HttpGet("api/v1/{role:regex(^(traveler|provider|admin)$)}/service-ops/{id:long}")]
    public async Task<IActionResult> ReadOperations(string role, long id, CancellationToken token) =>
        Respond(await Sender.Send(new ServiceOperations(role, id, null), token));

    [Authorize]
    [HttpPost("api/v1/{role:regex(^(traveler|provider|admin)$)}/service-ops/{id:long}")]
    public async Task<IActionResult> ApplyOperation(string role, long id, [FromBody] UseChange change, CancellationToken token) =>
        Respond(await Sender.Send(new ServiceOperations(role, id, change), token));

    /// <summary>Change requests of a confirmed booking (time, end, count, service): read, propose, accept/reject/withdraw.</summary>
    [Authorize]
    [HttpGet("api/v1/{role:regex(^(traveler|provider)$)}/service-ops/{id:long}/changes")]
    public async Task<IActionResult> ReadChanges(string role, long id, CancellationToken token) =>
        Respond(await Sender.Send(new ServiceChanges(role, id), token));

    [Authorize]
    [HttpPost("api/v1/{role:regex(^(traveler|provider)$)}/service-ops/{id:long}/changes")]
    public async Task<IActionResult> ProposeChange(string role, long id, [FromBody] ChangeProposal proposal, CancellationToken token) =>
        Respond(await Sender.Send(new ServiceChanges(role, id, proposal), token));

    [Authorize]
    [HttpPost("api/v1/{role:regex(^(traveler|provider)$)}/service-ops/{id:long}/changes/{changeId:int:min(1)}")]
    public async Task<IActionResult> DecideChange(string role, long id, int changeId, [FromBody] ChangeDecision decision,
        CancellationToken token) =>
        Respond(await Sender.Send(new ServiceChanges(role, id, null, changeId, decision), token));

    [AllowAnonymous]
    [HttpGet("api/v1/commercial-services/poi/{poiId:long}/options")]
    public async Task<IActionResult> Options(long poiId, CancellationToken token) =>
        Respond(await Sender.Send(new ListBookableServiceOptions(false, poiId), token));

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpGet("api/v1/provider/commercial-services")]
    public async Task<IActionResult> ProviderOptions(CancellationToken token) =>
        Respond(await Sender.Send(new ListBookableServiceOptions(true), token));

    [AllowAnonymous]
    [HttpGet("api/v1/commercial-services/{serviceId:long}/availability")]
    public async Task<IActionResult> Availability(long serviceId, [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to, CancellationToken token) =>
        Respond(await Sender.Send(new ListCommercialServiceSlots(serviceId, false, from, to), token));

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpGet("api/v1/provider/commercial-services/{serviceId:long}/availability")]
    public async Task<IActionResult> ProviderAvailability(long serviceId, [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to, CancellationToken token) =>
        Respond(await Sender.Send(new ListCommercialServiceSlots(serviceId, true, from, to), token));

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpPut("api/v1/provider/commercial-services/{serviceId:long}/availability/{startsAt}")]
    public async Task<IActionResult> Publish(long serviceId, DateTimeOffset startsAt,
        [FromBody] PublishAvailabilityBody body, CancellationToken token) =>
        body.Quantity is int quantity
            ? Respond(await Sender.Send(new PublishCommercialServiceSlot(serviceId, startsAt, quantity), token))
            : BadRequest();

    /// <summary>TM-231 spec §7: the service's payment policy and whether online payment can be chosen.</summary>
    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpGet("api/v1/provider/commercial-services/{serviceId:long}/payment-policy")]
    public async Task<IActionResult> GetPaymentPolicy(long serviceId, CancellationToken token) =>
        Respond(await Sender.Send(new GetServicePaymentPolicy(serviceId), token));

    /// <summary>TM-231 spec §7: PayAtVenue, Full or Deposit (10-90%); Full/Deposit need a Ready channel (409).</summary>
    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpPut("api/v1/provider/commercial-services/{serviceId:long}/payment-policy")]
    public async Task<IActionResult> UpdatePaymentPolicy(long serviceId, [FromBody] PaymentPolicyBody body,
        CancellationToken token) =>
        Respond(await Sender.Send(
            new UpdateServicePaymentPolicy(serviceId, body.PaymentPolicy ?? string.Empty, body.DepositPercent), token));

    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpPost("api/v1/traveler/service-booking-requests")]
    public async Task<IActionResult> Submit([FromBody] SubmitServiceBookingBody body,
        [FromHeader(Name = "Idempotency-Key")] Guid idempotencyKey, CancellationToken token) =>
        Respond(await Sender.Send(new SubmitCommercialServiceBooking(body, idempotencyKey), token));

    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpGet("api/v1/traveler/service-booking-requests")]
    public async Task<IActionResult> Requests(
        [FromQuery] long? beforeId,
        [FromQuery] string? category = null,
        [FromQuery] string? status = null,
        [FromQuery] long? itineraryId = null,
        CancellationToken token = default) =>
        Respond(await Sender.Send(new ListTravelerServiceBookings(beforeId, category, status, itineraryId), token));

    [Authorize(Roles = nameof(UserRole.Traveler))]
    // TM-231 D1/D2: pending, awaiting payment or confirmed (before start); the receipt carries the refund owed.
    [HttpPost("api/v1/traveler/service-booking-requests/{bookingId:long:min(1)}/cancel")]
    public async Task<IActionResult> Cancel(long bookingId, CancellationToken token, [FromQuery] decimal? expectedRefund = null) =>
        Respond(await Sender.Send(new CancelTravelerServiceBooking(bookingId, expectedRefund), token));

    /// <summary>TM-231 plan C3 (spec §12.3 C1–C4): create or reuse the payOS link of an accepted prepaid request.</summary>
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpPost("api/v1/traveler/service-booking-requests/{bookingId:long:min(1)}/payments")]
    public async Task<IActionResult> CreatePaymentLink(long bookingId, CancellationToken token) =>
        Respond(await Sender.Send(new CreateServicePaymentLink(bookingId), token));

    /// <summary>TM-231 plan C6 (spec C15): one booking with its payment state; AwaitingPayment until verified.</summary>
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpGet("api/v1/traveler/service-booking-requests/{bookingId:long:min(1)}")]
    public async Task<IActionResult> GetTravelerBooking(long bookingId, CancellationToken token) =>
        Respond(await Sender.Send(new GetTravelerServiceBooking(bookingId), token));

    /// <summary>TM-231 plan C6 (spec C15): asks payOS for the booking's links after the traveler returns from checkout.</summary>
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpPost("api/v1/traveler/service-booking-requests/{bookingId:long:min(1)}/payments/sync")]
    public async Task<IActionResult> SyncPayment(long bookingId, CancellationToken token) =>
        Respond(await Sender.Send(new SyncServicePayment(bookingId), token));

    /// <summary>TM-231 plan C6 (spec C13): completes the Mock link; 404 unless the server runs the Mock provider.</summary>
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpPost("api/v1/traveler/service-booking-requests/{bookingId:long:min(1)}/payments/mock-complete")]
    public async Task<IActionResult> MockCompletePayment(long bookingId, CancellationToken token) =>
        Respond(await Sender.Send(new MockCompleteServicePayment(bookingId), token));

    /// <summary>The traveler accepts (new booking at the suggested time) or declines the provider's suggested time.</summary>
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpPost("api/v1/traveler/service-booking-requests/{bookingId:long:min(1)}/suggestion/{answer:regex(^(accept|decline)$)}")]
    public async Task<IActionResult> AnswerSuggestion(long bookingId, string answer,
        [FromHeader(Name = "Idempotency-Key")] Guid idempotencyKey, CancellationToken token,
        [FromQuery] decimal? expectedAmount = null) =>
        Respond(await Sender.Send(new AnswerServiceSuggestion(bookingId, answer == "accept", idempotencyKey, expectedAmount), token));

    public sealed record RefundReviewBody(string Decision, string Version, string? Evidence);

    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpPost("api/v1/traveler/service-booking-requests/{id:long:min(1)}/refund-review")]
    public async Task<IActionResult> Review(long id, [FromBody] RefundReviewBody body, CancellationToken token) =>
        Respond(await Sender.Send(new ReviewServiceRefund(id, body.Decision, body.Version, null), token));

    [Authorize(Roles = nameof(UserRole.Staff))]
    [HttpPost("api/v1/admin/service-bookings/refunds/{id:long:min(1)}/review")]
    public async Task<IActionResult> Resolve(long id, [FromBody] RefundReviewBody body, CancellationToken token) =>
        Respond(await Sender.Send(new ReviewServiceRefund(id, body.Decision, body.Version, body.Evidence), token));

    private IActionResult Respond<T>(Result<T> result)
    {
        if (result.IsSuccess) return Ok(result.Value);
        var status = result.ErrorCode switch
        {
            ProviderRequestErrors.Forbidden => StatusCodes.Status403Forbidden,
            ProviderRequestErrors.NotFound => StatusCodes.Status404NotFound,
            ProviderRequestErrors.InvalidState or ProviderRequestErrors.VersionConflict
                or ServiceChangesHandler.NoCapacity
                or CommercialServiceBookingHandler.SlotUnavailable
                or CommercialServiceBookingHandler.QuantityUnavailable
                or CommercialServiceBookingHandler.ServiceUnavailable
                or CommercialServiceErrorCodes.ChannelNotReady
                or CommercialServiceErrorCodes.DuplicateActiveRequest
                or CommercialServiceErrorCodes.PriceChanged
                or CommercialServiceErrorCodes.PaymentWindowClosed
                or CommercialServiceErrorCodes.PaymentLinkInProgress => StatusCodes.Status409Conflict,
            CommercialServiceErrorCodes.AmountTooSmall
                or CommercialServiceErrorCodes.TooSoon => StatusCodes.Status422UnprocessableEntity,
            CommercialServiceErrorCodes.PaymentGatewayUnavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };
        return Problem(title: result.ErrorMessage, statusCode: status,
            extensions: new Dictionary<string, object?> { ["errorCode"] = result.ErrorCode });
    }

    public sealed record PublishAvailabilityBody(int? Quantity);

    public sealed record PaymentPolicyBody(string? PaymentPolicy, int? DepositPercent);
}