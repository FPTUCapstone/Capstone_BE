using FluentAssertions;

using TripMate.Application.Features.Tours.MarketPrices;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.Tours.MarketPrices;

public sealed class TourMarketPriceCalculatorTests
{
    [Fact]
    public void BuildSummary_WhenEmpty_ReturnsNoReferences()
    {
        TourMarketPriceSummaryDto summary = TourMarketPriceCalculator.BuildSummary(1_350_000, []);

        summary.ReferenceCount.Should().Be(0);
        summary.Position.Should().Be(TourMarketPricePositions.NoReferences);
        summary.LowestExternalPrice.Should().BeNull();
        summary.AverageExternalPrice.Should().BeNull();
        summary.SavingsVsAverageVnd.Should().BeNull();
        summary.LastObservedAtUtc.Should().BeNull();
    }

    [Fact]
    public void BuildSummary_WhenTripMateCheaperThanAverage_ReturnsCheaperPositionAndSavings()
    {
        DateTimeOffset t1 = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        DateTimeOffset t2 = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
        MarketPriceReferenceSnapshot[] snapshots =
        [
            new(1, "Klook", "Tour Bà Nà Klook", "https://www.klook.com/vi/a", 1_500_000m, 1, "Buffet", null, t1),
            new(2, "Traveloka", "Tour Bà Nà Traveloka", "https://www.traveloka.com/b", 1_700_000m, 1, "Buffet", null, t2),
        ];

        TourMarketPriceSummaryDto summary = TourMarketPriceCalculator.BuildSummary(1_350_000, snapshots);

        summary.ReferenceCount.Should().Be(2);
        summary.LowestExternalPrice.Should().Be(1_500_000);
        summary.HighestExternalPrice.Should().Be(1_700_000);
        summary.AverageExternalPrice.Should().Be(1_600_000);
        summary.SavingsVsLowestVnd.Should().Be(150_000);
        summary.SavingsVsLowestPercent.Should().Be(10.0m);
        summary.SavingsVsAverageVnd.Should().Be(250_000);
        summary.SavingsVsAveragePercent.Should().Be(15.6m);
        summary.Position.Should().Be(TourMarketPricePositions.Cheaper);
        summary.LastObservedAtUtc.Should().Be(t2.UtcDateTime);
    }

    [Fact]
    public void BuildSummary_WhenWithinThreePercentBand_ReturnsSimilar()
    {
        DateTimeOffset observed = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
        MarketPriceReferenceSnapshot[] snapshots =
        [
            new(1, "Klook", "Tour A", "https://www.klook.com/vi/a", 1_020_000m, 1, null, null, observed),
        ];

        TourMarketPriceSummaryDto summary = TourMarketPriceCalculator.BuildSummary(1_000_000, snapshots);

        summary.Position.Should().Be(TourMarketPricePositions.Similar);
        summary.SavingsVsAverageVnd.Should().Be(20_000);
    }

    [Fact]
    public void BuildSummary_WhenTripMateHigherThanAverage_ReturnsHigherAndNegativeDelta()
    {
        DateTimeOffset observed = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
        MarketPriceReferenceSnapshot[] snapshots =
        [
            new(1, "Klook", "Tour A", "https://www.klook.com/vi/a", 1_000_000m, 1, null, null, observed),
        ];

        TourMarketPriceSummaryDto summary = TourMarketPriceCalculator.BuildSummary(1_150_000, snapshots);

        summary.Position.Should().Be(TourMarketPricePositions.Higher);
        summary.SavingsVsAverageVnd.Should().Be(-150_000);
        summary.SavingsVsAveragePercent.Should().Be(-15.0m);
    }

    [Fact]
    public void BuildQuickSearchLinks_EncodesTitleAndAppendsPrimaryDestinationWhenMissing()
    {
        IReadOnlyList<ExternalTourSearchLinkDto> links =
            TourMarketPriceCalculator.BuildQuickSearchLinks("Bà Nà Hills 1 ngày", ["Đà Nẵng"]);

        links.Should().HaveCount(4);
        links.Select(link => link.SourceName).Should().ContainInOrder("Klook", "Traveloka", "GetYourGuide", "Google");
        links.Should().OnlyContain(link => TourMarketPriceReference.IsValidExternalUrl(link.SearchUrl));
        links[0].SearchUrl.Should().Contain(Uri.EscapeDataString("Đà Nẵng"));
    }

    [Theory]
    [InlineData("https://www.klook.com/vi/search/result/?query=Ba+Na", true)]
    [InlineData("http://example.com/tour", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ftp://example.com/tour", false)]
    [InlineData("not-a-url", false)]
    [InlineData("", false)]
    public void IsValidExternalUrl_AllowsOnlyHttpAndHttps(string url, bool expected)
    {
        TourMarketPriceReference.IsValidExternalUrl(url).Should().Be(expected);
    }
}