using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Personalization;

namespace TripMate.Application.UnitTests.Features.Scheduling.Common;

public sealed class MatrixCandidateSelectorTests
{
    [Fact]
    public void Select_ReservesMandatoryCapacityAndUsesFrozenOptionalOrder()
    {
        MatrixCandidateSelection result = MatrixCandidateSelector.Select(
            mandatoryPoiIds: [9, 3],
            optionalCandidates:
            [
                Entry(30, effectiveScore: 0.7m),
                Entry(10, effectiveScore: 0.9m),
                Entry(20, effectiveScore: 0.8m),
            ],
            maximumCandidates: 4);

        result.OrderedPoiIds.Should().Equal(3L, 9L, 10L, 20L);
        result.OptionalCapacity.Should().Be(2);
        result.SelectedOptionalCount.Should().Be(2);
        result.DroppedOptionalCount.Should().Be(1);
    }

    [Fact]
    public void Select_ShuffledEqualCandidates_EndsTieBreakAtPoiId()
    {
        PoiRankingSnapshotEntry first = Entry(20, 0.5m);
        PoiRankingSnapshotEntry second = Entry(10, 0.5m);

        MatrixCandidateSelection result = MatrixCandidateSelector.Select(
            mandatoryPoiIds: [],
            optionalCandidates: [first, second],
            maximumCandidates: 2);

        result.OrderedPoiIds.Should().Equal(10L, 20L);
    }

    [Fact]
    public void Select_DuplicateAcrossMandatoryAndOptional_ThrowsControlledArgumentException()
    {
        Action action = () => MatrixCandidateSelector.Select(
            mandatoryPoiIds: [10],
            optionalCandidates: [Entry(10, 0.5m)],
            maximumCandidates: 2);

        action.Should().Throw<ArgumentException>()
            .WithMessage("*duplicate*10*");
    }

    [Fact]
    public void Select_SkewedOptionalGroups_ReservesDiversityGroupRepresentationInCanonicalOrder()
    {
        var cultural = Enumerable.Range(1, 25)
            .Select(i => Entry(i, 0.90m - (i * 0.001m), category: i % 2 == 0 ? "Văn hóa" : "Bảo tàng"));
        var beaches = Enumerable.Range(101, 5)
            .Select(i => Entry(i, 0.35m - ((i - 100) * 0.001m), category: "Bãi biển"));
        var nature = Enumerable.Range(201, 5)
            .Select(i => Entry(i, 0.30m - ((i - 200) * 0.001m), category: "Thiên nhiên"));
        var adventure = Enumerable.Range(301, 5)
            .Select(i => Entry(i, 0.25m - ((i - 300) * 0.001m), category: "Công viên chủ đề"));

        var optional = cultural.Concat(beaches).Concat(nature).Concat(adventure).ToArray();

        MatrixCandidateSelection result = MatrixCandidateSelector.Select(
            mandatoryPoiIds: [900, 800],
            optionalCandidates: optional.Reverse().ToArray(),
            maximumCandidates: 18);

        result.OptionalCapacity.Should().Be(16);
        result.SelectedOptionalCount.Should().Be(16);
        result.DroppedOptionalCount.Should().Be(optional.Length - 16);
        result.OrderedPoiIds.Take(2).Should().Equal(800L, 900L);

        long[] selectedOptional = result.OrderedPoiIds.Skip(2).ToArray();
        selectedOptional.Count(id => id is >= 101 and <= 105).Should().Be(2);
        selectedOptional.Count(id => id is >= 201 and <= 205).Should().Be(2);
        selectedOptional.Count(id => id is >= 301 and <= 305).Should().Be(2);
        selectedOptional.Count(id => id is >= 1 and <= 25).Should().Be(10);

        // Selected optional IDs stay in descending score order (Culture first, then Beach, Nature, Adventure).
        Dictionary<long, decimal> scoreById = optional.ToDictionary(e => e.PoiId, e => e.EffectiveDesirabilityScore);
        selectedOptional.Select(id => scoreById[id]).Should().BeInDescendingOrder();
    }

    private static PoiRankingSnapshotEntry Entry(
        long id,
        decimal effectiveScore,
        string? category = null) =>
        new(
            id,
            TripMateBaseScore: effectiveScore,
            EffectiveDesirabilityScore: effectiveScore,
            ScenicScoreForRanking: 5m,
            PhotoRatingForRanking: 5m,
            ExplorationDistanceForRanking: 1m,
            EstimatedVisitCostForRanking: 10_000m,
            CategoryName: category);
}