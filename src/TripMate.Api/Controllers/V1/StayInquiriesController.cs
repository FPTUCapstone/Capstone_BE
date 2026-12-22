using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.CommercialServices.Management;
using TripMate.Application.Features.CommercialServices.Stays;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

public sealed class StayInquiriesController(ISender sender) : ApiControllerBase(sender)
{
    [AllowAnonymous]
    [HttpGet("api/v1/stays")]
    public async Task<IActionResult> Catalog([FromQuery] string? query, [FromQuery] long? beforeId,
        [FromQuery(Name = PublicCommercialServicesController.NearbyLatitudeParameter)] decimal? latitude,
        [FromQuery(Name = PublicCommercialServicesController.NearbyLongitudeParameter)] decimal? longitude,
        [FromQuery] decimal? radiusKm, [FromQuery] bool? acceptingRequests, CancellationToken token)
    {
        // Any location parameter switches to "near me"; the handler rejects an incomplete one.
        var near = latitude is null && longitude is null && radiusKm is null
            ? null
            : new StayNearbyOrigin(latitude, longitude, radiusKm);
        return Respond(await Sender.Send(
            new ListStayFacilities(null, query, beforeId, false, Near: near, AcceptingRequests: acceptingRequests), token));
    }

    [AllowAnonymous]
    [HttpGet("api/v1/stays/{poiId:long:min(1)}")]
    public async Task<IActionResult> Detail(long poiId, CancellationToken token)
    {
        var result = await Sender.Send(new ListStayFacilities(null, null, null, false, poiId), token);
        if (!result.IsSuccess) return Respond(result);
        return result.Value!.Count == 0 ? NotFound() : Ok(result.Value[0]);
    }

    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpGet("api/v1/traveler/itineraries/{itineraryId:long:min(1)}/stay-suggestions")]
    public async Task<IActionResult> Suggestions(long itineraryId, CancellationToken token) =>
        Respond(await Sender.Send(new ListStayFacilities(itineraryId, null, null, false), token));

    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpPost("api/v1/traveler/stay-inquiries")]
    public async Task<IActionResult> Submit([FromBody] StayInquiryBody body,
        [FromHeader(Name = "Idempotency-Key")] Guid key, CancellationToken token) =>
        Respond(await Sender.Send(new SubmitStayInquiry(body, key), token));

    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpGet("api/v1/traveler/stay-inquiries")]
    public async Task<IActionResult> TravelerRequests([FromQuery] long? itineraryId, [FromQuery] long? beforeId,
        [FromQuery] string? status, CancellationToken token) =>
        Respond(await Sender.Send(new ListStayInquiries(false, itineraryId, beforeId, status), token));

    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpGet("api/v1/traveler/stay-inquiries/{id:long:min(1)}")]
    public async Task<IActionResult> TravelerRequest(long id, CancellationToken token) =>
        Respond(await Sender.Send(new GetStayInquiry(id, false), token));

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpGet("api/v1/provider/stay-listings")]
    public async Task<IActionResult> ProviderListings([FromQuery] long? beforeId, CancellationToken token) =>
        Respond(await Sender.Send(new ListStayFacilities(null, null, beforeId, true), token));

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpPut("api/v1/provider/stay-listings/{poiId:long:min(1)}")]
    public async Task<IActionResult> Publish(long poiId, [FromBody] ListingBody body, CancellationToken token) =>
        Respond(await Sender.Send(new PublishStayFacility(poiId, body.Description, body.Published, body.AcceptingRequests), token));

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpPost("api/v1/provider/stay-listings/{poiId:long:min(1)}/photo")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 6 * 1024 * 1024)]
    public async Task<IActionResult> UploadPhoto(long poiId, IFormFile? file, CancellationToken token)
    {
        if (file is null || file.Length <= 0)
        {
            return Problem(
                title: "Vui lòng chọn tệp ảnh hợp lệ.",
                statusCode: StatusCodes.Status400BadRequest,
                extensions: new Dictionary<string, object?> { ["errorCode"] = StayInquiryHandler.InvalidPhotoCode });
        }

        await using var stream = file.OpenReadStream();
        var result = await Sender.Send(
            new UploadStayFacilityPhoto(poiId, new ProviderImageFile(stream, file.Length, file.FileName, file.ContentType)),
            token);
        return Respond(result);
    }

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpGet("api/v1/provider/stay-inquiries")]
    public async Task<IActionResult> ProviderRequests([FromQuery] long? beforeId, [FromQuery] string? status, CancellationToken token) =>
        Respond(await Sender.Send(new ListStayInquiries(true, null, beforeId, status), token));

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpGet("api/v1/provider/stay-inquiries/{id:long:min(1)}")]
    public async Task<IActionResult> ProviderRequest(long id, CancellationToken token) =>
        Respond(await Sender.Send(new GetStayInquiry(id, true), token));

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpPost("api/v1/provider/stay-inquiries/{id:long:min(1)}/reply")]
    public async Task<IActionResult> Reply(long id, [FromBody] ReplyBody body, CancellationToken token) =>
        Respond(await Sender.Send(new ReplyToStayInquiry(id, body.Declined, body.Reply), token));

    /// <summary>TM-231 spec §7, §12.5 E1/E2: answer an inquiry with an offer for one of the POI's hotel services.</summary>
    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpPost("api/v1/provider/stay-inquiries/{id:long:min(1)}/offers")]
    public async Task<IActionResult> CreateOffer(long id, [FromBody] OfferBody body, CancellationToken token) =>
        Respond(await Sender.Send(new CreateServiceOffer(id, body.ServiceId, body.Quantity, body.TotalPrice, body.Note), token));

    [Authorize(Roles = nameof(UserRole.ServiceProvider))]
    [HttpPost("api/v1/provider/service-offers/{offerId:long:min(1)}/withdraw")]
    public async Task<IActionResult> WithdrawOffer(long offerId, CancellationToken token) =>
        Respond(await Sender.Send(new WithdrawServiceOffer(offerId), token));

    /// <summary>TM-231 spec §7, §12.5 E3: accepting creates the booking; repeating returns the same booking.</summary>
    [Authorize(Roles = nameof(UserRole.Traveler))]
    [HttpPost("api/v1/traveler/service-offers/{offerId:long:min(1)}/accept")]
    public async Task<IActionResult> AcceptOffer(long offerId, CancellationToken token, [FromQuery] string? terms = null) =>
        Respond(await Sender.Send(new AcceptServiceOffer(offerId, terms), token));

    [Authorize(Roles = nameof(UserRole.Traveler) + "," + nameof(UserRole.ServiceProvider))]
    [HttpPost("api/v1/stays/ownership-claims")]
    public async Task<IActionResult> Claim([FromBody] ClaimBody body, CancellationToken token) =>
        Respond(await Sender.Send(new RequestStayOwnership(body.PoiId, body.Evidence), token));

    [Authorize(Roles = nameof(UserRole.Traveler) + "," + nameof(UserRole.ServiceProvider))]
    [HttpGet("api/v1/stays/ownership-claims")]
    public async Task<IActionResult> MyClaims([FromQuery] long? beforeId, [FromQuery] long? poiId, CancellationToken token) =>
        Respond(await Sender.Send(new ListStayOwnershipClaims(false, beforeId, poiId), token));

    [Authorize(Roles = nameof(UserRole.Staff))]
    [HttpGet("api/v1/admin/stay-ownership-claims")]
    public async Task<IActionResult> Claims([FromQuery] long? beforeId, CancellationToken token) =>
        Respond(await Sender.Send(new ListStayOwnershipClaims(true, beforeId), token));

    [Authorize(Roles = nameof(UserRole.Staff))]
    [HttpPost("api/v1/admin/stay-ownership-claims/{id:long:min(1)}/review")]
    public async Task<IActionResult> ReviewClaim(long id, [FromBody] ReviewClaimBody body, CancellationToken token) =>
        Respond(await Sender.Send(new ReviewStayOwnership(id, body.Approved, body.Note), token));

    private IActionResult Respond<T>(Result<T> result)
    {
        if (result.IsSuccess) return Ok(result.Value);
        return Problem(title: result.ErrorMessage, statusCode: result.ErrorCode switch
        {
            "Stay.Forbidden" => 403,
            "Stay.NotFound" => 404,
            "Stay.Conflict" or StayInquiryHandler.FacilityClosedCode
                or CommercialServiceErrorCodes.OfferNotOpen or CommercialServiceErrorCodes.OfferExpired
                or CommercialServiceErrorCodes.OfferServiceMismatch or CommercialServiceErrorCodes.ChannelNotReady
                or CommercialServiceBookingHandler.ServiceUnavailable => 409,
            CommercialServiceErrorCodes.AmountTooSmall => 422,
            StayInquiryHandler.PhotoStorageUnavailableCode => 503,
            _ => 400,
        }, extensions: new Dictionary<string, object?> { ["errorCode"] = result.ErrorCode });
    }

    public sealed record ListingBody(string? Description, bool Published, bool AcceptingRequests);
    public sealed record ReplyBody(string? Reply, bool Declined);
    public sealed record OfferBody(long ServiceId, int Quantity, decimal TotalPrice, string? Note);
    public sealed record ClaimBody(long PoiId, string? Evidence);
    public sealed record ReviewClaimBody(bool Approved, string? Note);
}