namespace TripMate.Application.Features.CommercialServices.Nearby;

/// <summary>A page of nearby services. Deliberately carries no echo of the caller's coordinates (N3).</summary>
public sealed record NearbyCommercialServicePageDto(
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    decimal RadiusKm,
    IReadOnlyList<NearbyCommercialServiceDto> Items);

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
    decimal DistanceKm);