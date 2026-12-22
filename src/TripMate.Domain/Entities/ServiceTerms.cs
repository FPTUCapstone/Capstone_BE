namespace TripMate.Domain.Entities;

/// <summary>
/// TM-253 (D3): the service terms a traveler agreed to when the request was sent, kept in the service record
/// (<see cref="ServiceUse.Terms"/>) so a later edit of the service never changes an existing booking. The provider's
/// phone and email are not terms: they stay live, so the traveler always reaches the current hotline.
/// </summary>
/// <param name="PriceAmount">The unit price; null when the price came from a stay offer, which only has a total.</param>
/// <param name="ProviderNote">The provider's free-text note; it never states or changes the refund.</param>
/// <param name="CancellationRule">Which platform cancellation table applies (<see cref="RuleFor"/>).</param>
/// <param name="ServiceId">The service these terms describe; null on terms written before it was recorded
/// (see <see cref="ServiceBooking.AgreedTerms"/>).</param>
public sealed record ServiceTerms(
    DateTimeOffset SavedAt,
    string ServiceName,
    decimal? PriceAmount,
    string PriceUnit,
    bool PriceIncludesTax,
    string? LocationLabel,
    string? Instructions,
    string? Address,
    decimal? Latitude,
    decimal? Longitude,
    decimal? SecurityPerUnit,
    string? ProviderNote,
    string CancellationRule,
    long? ServiceId = null)
{
    /// <summary>Prepaid: 100 % from 48 h before the start, 50 % from 24 h, then nothing (ServiceBooking.RefundPercentFor).</summary>
    public const string RuleTiered = "Tiered48h24h";

    /// <summary>Pay at the venue: nothing is paid online, so cancelling before the start costs nothing.</summary>
    public const string RuleFreeBeforeStart = "FreeBeforeStart";

    public static string RuleFor(string paymentPolicy) =>
        paymentPolicy == CommercialService.PaymentPolicyPayAtVenue ? RuleFreeBeforeStart : RuleTiered;

    public static ServiceTerms Capture(CommercialService service, string paymentPolicy, ServicePlace? place,
        DateTimeOffset nowUtc, bool priceFromOffer = false)
    {
        ArgumentNullException.ThrowIfNull(service);
        return new ServiceTerms(nowUtc.ToUniversalTime(), service.Name, priceFromOffer ? null : service.PriceAmount,
            service.PriceUnit, service.PriceIncludesTax, service.FulfilmentLocationLabel,
            service.PickupOrArrivalInstructions, place?.Address, place?.Latitude, place?.Longitude,
            service.RefundableDepositAmount, service.CancellationPolicySummary, RuleFor(paymentPolicy), service.Id);
    }
}

/// <summary>Where a service is delivered, read from its point of interest when it has one.</summary>
public sealed record ServicePlace(string? Address, decimal? Latitude, decimal? Longitude);