using System.Globalization;

namespace TripMate.Application.Features.Tours.MarketPrices;

public static class TourMarketPriceErrorCodes
{
    public const string AccessRequired = "tour_market_price.access_required";
    public const string TourNotFound = "tour_market_price.tour_not_found";
    public const string ReferenceNotFound = "tour_market_price.not_found";
    public const string InvalidRequest = "tour_market_price.invalid_request";
    public const string LimitReached = "tour_market_price.limit_reached";
}

public static class TourMarketPricePositions
{
    public const string Cheaper = "Cheaper";
    public const string Similar = "Similar";
    public const string Higher = "Higher";
    public const string NoReferences = "NoReferences";
}

public sealed record TourMarketPriceReferenceDto(
    string ReferenceId,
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
    DateTime ObservedAtUtc);

public sealed record TourMarketPriceSummaryDto(
    int ReferenceCount,
    long? LowestExternalPrice,
    long? HighestExternalPrice,
    long? AverageExternalPrice,
    long? LowestExternalPricePerDay,
    long? AverageExternalPricePerDay,
    long? SavingsVsLowestVnd,
    decimal? SavingsVsLowestPercent,
    long? SavingsVsAverageVnd,
    decimal? SavingsVsAveragePercent,
    string Position,
    DateTime? LastObservedAtUtc);

public sealed record ExternalTourSearchLinkDto(
    string SourceName,
    string SearchUrl);

public sealed record TourMarketComparisonDto(
    string TourId,
    string TourTitle,
    IReadOnlyList<string> Destinations,
    int DurationDays,
    long TripMatePrice,
    long TripMatePricePerDay,
    string Currency,
    TourMarketPriceSummaryDto Summary,
    IReadOnlyList<TourMarketPriceReferenceDto> References,
    IReadOnlyList<ExternalTourSearchLinkDto> QuickSearchLinks,
    DateTime AsOfUtc);

public sealed record TourMarketPriceSummaryItemDto(
    string TourId,
    long TripMatePrice,
    TourMarketPriceSummaryDto Summary);

public sealed record TourMarketPriceSummariesResponseDto(
    IReadOnlyList<TourMarketPriceSummaryItemDto> Items,
    DateTime AsOfUtc);

public sealed record MarketPriceReferenceSnapshot(
    long ReferenceId,
    string SourceName,
    string ExternalTourTitle,
    string ExternalUrl,
    decimal PriceVnd,
    int DurationDays,
    string? InclusionsSummary,
    string? Notes,
    DateTimeOffset ObservedAtUtc);

public static class TourMarketPriceCalculator
{
    public const string Currency = "VND";
    public const decimal SimilarThresholdPercent = 3.0m;

    public static long ToWholeVnd(decimal amount) =>
        decimal.ToInt64(decimal.Round(amount, 0, MidpointRounding.AwayFromZero));

    public static long PricePerDay(long totalPrice, int durationDays) =>
        durationDays > 0
            ? (long)Math.Round((decimal)totalPrice / durationDays, 0, MidpointRounding.AwayFromZero)
            : totalPrice;

    public static decimal? ComputeDiffPercent(long tripMatePrice, long externalPrice)
    {
        if (externalPrice <= 0)
        {
            return null;
        }

        decimal diff = externalPrice - tripMatePrice;
        return Math.Round((diff / externalPrice) * 100m, 1, MidpointRounding.AwayFromZero);
    }

    public static TourMarketPriceReferenceDto MapReference(
        MarketPriceReferenceSnapshot source,
        long tripMatePrice)
    {
        long externalPrice = ToWholeVnd(source.PriceVnd);
        long perDay = PricePerDay(externalPrice, source.DurationDays);
        long diffVnd = externalPrice - tripMatePrice;
        decimal? diffPercent = ComputeDiffPercent(tripMatePrice, externalPrice);

        return new TourMarketPriceReferenceDto(
            source.ReferenceId.ToString(CultureInfo.InvariantCulture),
            source.SourceName,
            source.ExternalTourTitle,
            source.ExternalUrl,
            externalPrice,
            Currency,
            source.DurationDays,
            perDay,
            diffVnd,
            diffPercent,
            source.InclusionsSummary,
            source.Notes,
            source.ObservedAtUtc.UtcDateTime);
    }

    public static TourMarketPriceSummaryDto BuildSummary(
        long tripMatePrice,
        IReadOnlyList<MarketPriceReferenceSnapshot> activeReferences)
    {
        if (activeReferences.Count == 0)
        {
            return new TourMarketPriceSummaryDto(
                ReferenceCount: 0,
                LowestExternalPrice: null,
                HighestExternalPrice: null,
                AverageExternalPrice: null,
                LowestExternalPricePerDay: null,
                AverageExternalPricePerDay: null,
                SavingsVsLowestVnd: null,
                SavingsVsLowestPercent: null,
                SavingsVsAverageVnd: null,
                SavingsVsAveragePercent: null,
                Position: TourMarketPricePositions.NoReferences,
                LastObservedAtUtc: null);
        }

        long[] prices = activeReferences.Select(item => ToWholeVnd(item.PriceVnd)).ToArray();
        long[] perDayPrices = activeReferences
            .Select(item => PricePerDay(ToWholeVnd(item.PriceVnd), item.DurationDays))
            .ToArray();

        long lowest = prices.Min();
        long highest = prices.Max();
        long average = (long)Math.Round(prices.Average(), 0, MidpointRounding.AwayFromZero);
        long lowestPerDay = perDayPrices.Min();
        long averagePerDay = (long)Math.Round(perDayPrices.Average(), 0, MidpointRounding.AwayFromZero);

        long savingsVsLowest = lowest - tripMatePrice;
        decimal? savingsVsLowestPercent = ComputeDiffPercent(tripMatePrice, lowest);
        long savingsVsAverage = average - tripMatePrice;
        decimal? savingsVsAveragePercent = ComputeDiffPercent(tripMatePrice, average);

        string position = savingsVsAveragePercent switch
        {
            >= SimilarThresholdPercent => TourMarketPricePositions.Cheaper,
            <= -SimilarThresholdPercent => TourMarketPricePositions.Higher,
            _ => TourMarketPricePositions.Similar,
        };

        DateTime lastObservedAtUtc = activeReferences.Max(item => item.ObservedAtUtc).UtcDateTime;

        return new TourMarketPriceSummaryDto(
            ReferenceCount: activeReferences.Count,
            LowestExternalPrice: lowest,
            HighestExternalPrice: highest,
            AverageExternalPrice: average,
            LowestExternalPricePerDay: lowestPerDay,
            AverageExternalPricePerDay: averagePerDay,
            SavingsVsLowestVnd: savingsVsLowest,
            SavingsVsLowestPercent: savingsVsLowestPercent,
            SavingsVsAverageVnd: savingsVsAverage,
            SavingsVsAveragePercent: savingsVsAveragePercent,
            Position: position,
            LastObservedAtUtc: lastObservedAtUtc);
    }

    public static IReadOnlyList<ExternalTourSearchLinkDto> BuildQuickSearchLinks(
        string tourTitle,
        IReadOnlyList<string> destinations)
    {
        string primaryDestination = destinations.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item))?.Trim()
            ?? string.Empty;
        string cleanTitle = tourTitle.Trim();
        string baseQuery = !string.IsNullOrWhiteSpace(primaryDestination)
            && !cleanTitle.Contains(primaryDestination, StringComparison.OrdinalIgnoreCase)
                ? $"{cleanTitle} {primaryDestination}"
                : cleanTitle;
        string encoded = Uri.EscapeDataString(baseQuery);
        string googleEncoded = Uri.EscapeDataString($"tour {baseQuery} giá");

        return
        [
            new ExternalTourSearchLinkDto(
                "Klook",
                $"https://www.klook.com/vi/search/result/?query={encoded}"),
            new ExternalTourSearchLinkDto(
                "Traveloka",
                $"https://www.traveloka.com/vi-vn/activities/search?st={encoded}"),
            new ExternalTourSearchLinkDto(
                "GetYourGuide",
                $"https://www.getyourguide.com/s/?q={encoded}"),
            new ExternalTourSearchLinkDto(
                "Google",
                $"https://www.google.com/search?q={googleEncoded}"),
        ];
    }
}