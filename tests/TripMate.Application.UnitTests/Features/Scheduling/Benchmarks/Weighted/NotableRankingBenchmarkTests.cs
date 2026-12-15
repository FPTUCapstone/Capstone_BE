using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

using Xunit;

namespace TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Weighted;

public sealed class NotableRankingBenchmarkTests
{
    [Fact]
    public void NotableCorpus_TagsOnlyTheFixedIds_AboutSevenPercent()
    {
        var city = NotableCorpus.Create();

        var tagged = city.Pois.Where(poi => NotablePoiTag.IsNotable(poi.Tags)).Select(poi => poi.Id).ToArray();

        tagged.Should().BeEquivalentTo(NotableCorpus.NotableIds);
        ((double)tagged.Length / city.Pois.Count).Should().BeInRange(0.05, 0.10);
        city.MandatoryPoiIds.Should().NotIntersectWith(NotableCorpus.NotableIds);
    }

    [Fact]
    public void NotableCorpus_LeavesTheSharedFixtureUntouched()
    {
        _ = NotableCorpus.Create();

        LookAlikeCityFactory.Create().Pois.Any(poi => NotablePoiTag.IsNotable(poi.Tags)).Should().BeFalse();
    }

    [Fact]
    public void Report_FailsWhenAPersonaLosesInterestMatchedStops()
    {
        var rows = new[]
        {
            new NotableRankingRow("p1", TravelerPace.Moderate, 0m, 4, 4, 0, 3),
            new NotableRankingRow("p1", TravelerPace.Moderate, 0.05m, 4, 4, 1, 2),
        };

        var report = new NotableRankingReport(0.05m, rows);

        report.NotableShareRises.Should().BeTrue();
        report.InterestMatchedDoesNotDrop.Should().BeFalse();
        report.Passed.Should().BeFalse();
        report.Render("2026-12-15").Should().Contain("Fail (AC-B1.3)");
    }

    [Fact]
    public void Report_PassesWhenShareRisesAndNothingElseGetsWorse()
    {
        var rows = new[]
        {
            new NotableRankingRow("p1", TravelerPace.Moderate, 0m, 4, 4, 0, 3),
            new NotableRankingRow("p1", TravelerPace.Moderate, 0.05m, 4, 4, 1, 3),
        };

        new NotableRankingReport(0.05m, rows).Passed.Should().BeTrue();
    }
}