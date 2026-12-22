using TripMate.Application.Features.Tours.MarketPrices;

namespace TripMate.Application.Features.Admin.Tours.MarketPrices;

public sealed record AdminTourMarketPriceListItemDto(
    string TourId,
    string Title,
    IReadOnlyList<string> Destinations,
    string OperatorName,
    string Status,
    int DurationDays,
    long BasePrice,
    string Currency,
    int TotalReferenceCount,
    int ActiveReferenceCount,
    TourMarketPriceSummaryDto Summary);

public sealed record PagedAdminTourMarketPriceListDto(
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    IReadOnlyList<AdminTourMarketPriceListItemDto> Items,
    DateTime AsOfUtc);

public sealed record AdminTourMarketPriceReferenceDto(
    string ReferenceId,
    string TourId,
    string SourceName,
    string ExternalTourTitle,
    string ExternalUrl,
    long PriceVnd,
    string Currency,
    int DurationDays,
    long PricePerDay,
    long PriceDiffVnd,
    decimal? PriceDiffPercent,
    string? InclusionsSummary,
    string? Notes,
    DateTime ObservedAtUtc,
    bool IsActive,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record AdminTourMarketPricesDto(
    string TourId,
    string Title,
    IReadOnlyList<string> Destinations,
    string OperatorName,
    string Status,
    int DurationDays,
    long BasePrice,
    long TripMatePricePerDay,
    string Currency,
    TourMarketPriceSummaryDto Summary,
    IReadOnlyList<AdminTourMarketPriceReferenceDto> References,
    IReadOnlyList<ExternalTourSearchLinkDto> QuickSearchLinks,
    DateTime AsOfUtc);