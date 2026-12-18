namespace TripMate.Application.Features.CommercialServices.Detail;

/// <param name="PaymentPolicy">TM-231 P1: how an accepted request is paid (PayAtVenue, or Full through payOS).</param>
/// <param name="BookingMode">TM-231 N6: ContactOnly when online payment is needed but the provider's channel is not Ready.</param>
public sealed record CommercialServiceDetailDto(
    long Id,
    long ProviderId,
    string Category,
    string Name,
    string ProviderName,
    string? ProviderContactEmail,
    string? ProviderContactPhone,
    string? Description,
    decimal PriceAmount,
    string CurrencyCode,
    string PriceUnit,
    bool PriceIncludesTax,
    decimal? RefundableDepositAmount,
    int? Capacity,
    IReadOnlyDictionary<string, object?> Attributes,
    string? CoverImageUrl,
    long? PoiId,
    string? FulfilmentLocationLabel,
    string? PickupOrArrivalInstructions,
    string? CancellationPolicySummary,
    DateTimeOffset LastUpdatedAtUtc,
    string PaymentPolicy,
    string BookingMode,
    int? DepositPercent = null);