using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.Stays;

/// <summary>
/// TM-231 spec §7, SB-12: the provider's priced answer to a hotel inquiry. <see cref="Status"/> is the effective status:
/// an open offer past its expiry reads as <see cref="ServiceOffer.Expired"/> even before the expiry job has run.
/// <see cref="AmountDueOnline"/> is what the traveler pays online under the service's current policy.
/// </summary>
public sealed record ServiceOfferView(long Id, long StayInquiryId, long ServiceId, string ServiceName,
    DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, int Quantity, decimal TotalPrice, string? Note, string Status,
    DateTimeOffset ExpiresAtUtc, long? ServiceBookingId, string PaymentPolicy, int? DepositPercent, decimal AmountDueOnline,
    ReturnTerms? ReturnTerms = null,
    string? FulfilmentLocationLabel = null, string? PickupOrArrivalInstructions = null)
{
    public static ServiceOfferView From(ServiceOffer offer, CommercialService service, DateTimeOffset nowUtc) => new(
        offer.Id, offer.StayInquiryId, offer.ServiceId, service.Name, offer.StartAtUtc, offer.EndAtUtc, offer.Quantity,
        offer.TotalPrice, offer.Note,
        offer.Status == ServiceOffer.Open && !offer.IsOpenAt(nowUtc) ? ServiceOffer.Expired : offer.Status,
        offer.ExpiresAtUtc, offer.ServiceBookingId, service.PaymentPolicy, service.DepositPercent,
        ServiceBooking.AmountDueOnlineFor(service.PaymentPolicy, service.DepositPercent, offer.TotalPrice),
        LateFeePolicy.For(service),
        service.FulfilmentLocationLabel,
        service.PickupOrArrivalInstructions);
}

/// <summary>Spec §12.5 E1/E2: the provider answers an inquiry with an offer for one hotel service of that POI.</summary>
public sealed record CreateServiceOffer(long InquiryId, long ServiceId, int Quantity, decimal TotalPrice, string? Note)
    : IRequest<Result<ServiceOfferView>>;

public sealed record WithdrawServiceOffer(long OfferId) : IRequest<Result<ServiceOfferView>>;

/// <summary>Spec §12.5 E3: the traveler accepts; the result is the booking receipt (same booking on a repeat).</summary>
public sealed record AcceptServiceOffer(long OfferId, string? ExpectedTerms = null) : IRequest<Result<CommercialServiceSubmission>>;