namespace TripMate.Application.Features.CommercialServices.Common;

public static class CommercialServiceErrorCodes
{
    public const string NotFound = "CommercialService.NotFound";

    /// <summary>TM-231 spec §8: an online policy (Full/Deposit) needs the provider's payment channel to be Ready.</summary>
    public const string ChannelNotReady = "ServiceBooking.ChannelNotReady";
}