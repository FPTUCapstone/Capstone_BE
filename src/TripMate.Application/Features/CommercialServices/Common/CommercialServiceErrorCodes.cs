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

    /// <summary>TM-231 §12.2 B8: accepting a prepaid request would leave less than the minimum time to pay (422).</summary>
    public const string PaymentWindowTooShort = "ServiceBooking.PaymentWindowTooShort";
}