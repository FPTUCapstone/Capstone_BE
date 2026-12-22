namespace TripMate.Application.Features.CommercialServices.Common;

public static class CommercialServiceErrorCodes
{
    public const string NotFound = "CommercialService.NotFound";

    /// <summary>TM-231 spec §8: an online policy (Full/Deposit) needs the provider's payment channel to be Ready.</summary>
    public const string ChannelNotReady = "ServiceBooking.ChannelNotReady";

    /// <summary>TM-231 §12.2 B4: 0 &lt; amount due online &lt; the payOS minimum (422).</summary>
    public const string AmountTooSmall = "ServiceBooking.AmountTooSmall";

    /// <summary>TM-231 §12.2 B6: the traveler already has an active request for this service and start (409).</summary>
    public const string DuplicateActiveRequest = "ServiceBooking.DuplicateActiveRequest";

    /// <summary>
    /// TM-253 (D4): the requested start is less than <c>ServiceBooking.MinimumRequestLead</c> away, so the provider
    /// would have no time to answer before its response deadline (422).
    /// </summary>
    public const string TooSoon = "ServiceBooking.TooSoon";

    /// <summary>TM-253 (D3): the unit price or unit the traveler saw no longer matches the service (409).</summary>
    public const string PriceChanged = "ServiceBooking.PriceChanged";

    /// <summary>TM-231 §12.2 B8: accepting a prepaid request would leave less than the minimum time to pay (422).</summary>
    public const string PaymentWindowTooShort = "ServiceBooking.PaymentWindowTooShort";

    /// <summary>TM-231 §12.3 C1: the payment deadline has passed (409).</summary>
    public const string PaymentWindowClosed = "ServiceBooking.PaymentWindowClosed";

    /// <summary>TM-231 §12.3 C3: a link is still being created for this booking; retry shortly (409).</summary>
    public const string PaymentLinkInProgress = "ServiceBooking.PaymentLinkInProgress";

    /// <summary>TM-231 §12.3 C3: payOS did not create the link; the attempt is reconciled on the next request (503).</summary>
    public const string PaymentGatewayUnavailable = "ServiceBooking.PaymentGatewayUnavailable";

    /// <summary>TM-231 §12.4 D4: no refund is waiting for a transfer reference, or it was settled with another one (409).</summary>
    public const string RefundNotPending = "ServiceBooking.RefundNotPending";

    /// <summary>TM-231 §12.5 E3: the offer was withdrawn, replaced or already closed (409).</summary>
    public const string OfferNotOpen = "ServiceOffer.NotOpen";

    /// <summary>TM-231 §12.5 E3: the offer passed its expiry, or can no longer become a booking (409).</summary>
    public const string OfferExpired = "ServiceOffer.Expired";

    /// <summary>TM-231 §12.5 E1: the service is not an available hotel service of the inquiry's POI (409).</summary>
    public const string OfferServiceMismatch = "ServiceOffer.ServiceMismatch";
}