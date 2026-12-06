using FluentAssertions;

using TripMate.Application.Features.Scheduling.Personalization;

namespace TripMate.Application.UnitTests.Features.Scheduling.Personalization;

public sealed class ProviderPoolSelectorTests
{
    [Fact]
    public void Select_ShuffledCandidates_ReturnsCanonicalTopKAndDropCount()
    {
        ProviderPoolSelectionCandidate lower = Candidate(20, 0.4m, scenic: 10m);
        ProviderPoolSelectionCandidate tieHigherId = Candidate(30, 0.8m, scenic: 8m);
        ProviderPoolSelectionCandidate tieLowerId = Candidate(10, 0.8m, scenic: 8m);

        ProviderPoolSelection result = ProviderPoolSelector.Select(
            [lower, tieHigherId, tieLowerId],
            maximumCandidates: 2);

        result.Candidates.Select(candidate => candidate.Candidate.PoiId)
            .Should().Equal(10L, 30L);
        result.DroppedCount.Should().Be(1);
    }

    [Fact]
    public void Select_DuplicatePoiIds_ThrowsControlledArgumentException()
    {
        Action action = () => ProviderPoolSelector.Select(
            [Candidate(10, 0.8m), Candidate(10, 0.7m)],
            maximumCandidates: 2);

        action.Should().Throw<ArgumentException>()
            .WithMessage("*duplicate*10*");
    }

    [Fact]
    public void Select_SkewedCategoryDistribution_StratifiesAcrossDiversityGroupsDeterministically()
    {
        var culture = Enumerable.Range(1, 30)
            .Select(i => Candidate(i, baseScore: 0.90m - (i * 0.001m), category: i % 2 == 0 ? "Văn hóa" : "Bảo tàng"));
        var nature = Enumerable.Range(101, 6)
            .Select(i => Candidate(i, baseScore: 0.40m - ((i - 100) * 0.001m), category: "Thiên nhiên"));
        var beach = Enumerable.Range(201, 6)
            .Select(i => Candidate(i, baseScore: 0.30m - ((i - 200) * 0.001m), category: "Bãi biển"));
        var adventure = Enumerable.Range(301, 2)
            .Select(i => Candidate(i, baseScore: 0.20m - ((i - 300) * 0.001m), category: "Công viên chủ đề"));

        var input = culture.Concat(nature).Concat(beach).Concat(adventure).ToArray();
        var reversed = input.Reverse().ToArray();

        ProviderPoolSelection forwardResult = ProviderPoolSelector.Select(input, maximumCandidates: 20);
        ProviderPoolSelection reversedResult = ProviderPoolSelector.Select(reversed, maximumCandidates: 20);

        forwardResult.Candidates.Should().HaveCount(20);
        forwardResult.DroppedCount.Should().Be(input.Length - 20);
        forwardResult.Candidates.Select(c => c.Candidate.PoiId)
            .Should().Equal(reversedResult.Candidates.Select(c => c.Candidate.PoiId));

        // Culture & Museum must not starve Nature, Beach, or Adventure out of the pool.
        forwardResult.Candidates.Count(c => c.Candidate.PoiId is >= 101 and <= 106).Should().BeGreaterThanOrEqualTo(2);
        forwardResult.Candidates.Count(c => c.Candidate.PoiId is >= 201 and <= 206).Should().BeGreaterThanOrEqualTo(2);
        forwardResult.Candidates.Count(c => c.Candidate.PoiId is >= 301 and <= 302).Should().Be(2);

        // Selected pool remains ordered by canonical base score descending.
        forwardResult.Candidates.Select(c => c.BaseScore)
            .Should().BeInDescendingOrder();
    }

    private static ProviderPoolSelectionCandidate Candidate(
        long id,
        decimal baseScore,
        decimal? scenic = null,
        string category = "Culture") =>
        new(
            new PoiRankingInputCandidate(
                id,
                CategoryId: 1,
                $"POI {id}",
                category,
                [],
                scenic,
                PhotoRating: 5m,
                ExplorationDistanceForRanking: 1m,
                EstimatedVisitCostForRanking: 10_000m),
            baseScore);
}