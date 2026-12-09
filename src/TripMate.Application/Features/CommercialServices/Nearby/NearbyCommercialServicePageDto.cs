using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.Nearby;

/// <summary>A page of nearby services. Deliberately carries no echo of the caller's coordinates (N3).</summary>
public sealed record NearbyCommercialServicePageDto(
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    decimal RadiusKm,
    IReadOnlyList<NearbyCommercialServiceDto> Items);

/// <param name="BookingMode">
/// TM-231 N6: <see cref="BookingModeContactOnly"/> when the policy needs online payment (Full/Deposit) but the
/// provider's payment channel is not Ready, so a request could not be paid; otherwise <see cref="BookingModeRequest"/>.
/// </param>
/// <param name="DepositPercent">Only set for the Deposit policy.</param>
public sealed record NearbyCommercialServiceDto(
    long Id,
    string Category,
    string Name,
    string ProviderName,
    decimal PriceAmount,
    string CurrencyCode,
    string PriceUnit,
    string? CoverImageUrl,
    long PoiId,
    string PoiName,
    string? PoiAddress,
    decimal PoiLatitude,
    decimal PoiLongitude,
    decimal DistanceKm,
    string BookingMode,
    string PaymentPolicy,
    int? DepositPercent)
{
    public const string BookingModeRequest = "Request";
    public const string BookingModeContactOnly = "ContactOnly";

    public static string BookingModeFor(string paymentPolicy, bool channelReady) =>
        paymentPolicy == CommercialService.PaymentPolicyPayAtVenue || channelReady
            ? BookingModeRequest
            : BookingModeContactOnly;
}