using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Trips.Planning;

namespace TripMate.Application.UnitTests.Features.Trips;

public sealed class TripSplitTests
{
    // Day 1 is a Monday (1), day 2 a Tuesday (2).
    private static IReadOnlyList<TripDayFrame> Days(int count = 2) =>
        TripDayLayout.Build(
            TripTestData.Command(count),
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"),
            lodging: null,
            endPoi: null);

    private static GenerationCandidate Place(long id, decimal latitude = 16.05m, params byte[] openDays) =>
        new(
            id,
            $"P{id}",
            new RoutePoint(latitude, 108.21m, id),
            60,
            0m,
            (openDays.Length == 0 ? new byte[] { 0, 1, 2, 3, 4, 5, 6 } : openDays)
                .Select(day => new GenerationOpeningHours(day, new TimeOnly(8, 0), new TimeOnly(20, 0)))
                .ToArray());

    private static Dictionary<int, IReadOnlyList<long>> ByDay(params long[][] ids) =>
        ids.Select((list, index) => (index, list))
            .ToDictionary(entry => entry.index + 1, entry => (IReadOnlyList<long>)entry.list);

    [Fact]
    public void Split_TwoFarClusters_PutsEachClusterOnItsOwnDay()
    {
        var split = ChosenPlaceSplitter.Split(
            Days(),
            [Place(1, 16.00m), Place(2, 16.30m), Place(3, 16.01m), Place(4, 16.31m)]);

        split.Values.Select(ids => ids.Order().ToArray())
            .Should().BeEquivalentTo(new[] { new long[] { 1, 3 }, new long[] { 2, 4 } });
    }

    [Fact]
    public void Split_SevenNearbyPlacesTwoDays_Gives4And3()
    {
        var split = ChosenPlaceSplitter.Split(Days(), Enumerable.Range(1, 7).Select(id => Place(id)).ToArray());

        split.Values.Select(ids => ids.Count).Should().BeEquivalentTo([4, 3]);
    }

    [Fact]
    public void Split_PlaceOpenOnlyOnDay2Weekday_GoesToDay2()
    {
        var split = ChosenPlaceSplitter.Split(Days(), [Place(1, 16.05m, 2), Place(2)]);

        split[2].Should().Contain(1);
    }

    [Fact]
    public void Split_PlaceClosedEveryTripDay_IsOmitted()
    {
        var split = ChosenPlaceSplitter.Split(Days(), [Place(1, 16.05m, 5), Place(2)]);

        split.Values.SelectMany(ids => ids).Should().Equal(2);
    }

    [Fact]
    public async Task Rebalance_OverfullDay_MovesAPlaceToADayWithRoom()
    {
        var places = new[] { Place(1), Place(2), Place(3) };

        var result = await ChosenPlaceSplitter.RebalanceAsync(
            ByDay([1, 2, 3], []),
            Days(),
            places,
            (_, ids, _) => Task.FromResult<DateTimeOffset?>(ids.Count <= 2 ? TripTestData.Now : null),
            CancellationToken.None);

        result[1].Should().HaveCount(2);
        result[2].Should().HaveCount(1);
    }

    [Fact]
    public async Task Rebalance_NoDayAccepts_KeepsOriginalSplit()
    {
        var result = await ChosenPlaceSplitter.RebalanceAsync(
            ByDay([1, 2], []),
            Days(),
            [Place(1), Place(2)],
            (_, _, _) => Task.FromResult<DateTimeOffset?>(null),
            CancellationToken.None);

        result[1].Should().Equal(1, 2);
        result[2].Should().BeEmpty();
    }

    /// <summary>QA 2026-12-18 (BUG-08): a night market must not go to a day that ends before it can be visited.</summary>
    [Fact]
    public void Split_PlaceThatOpensTooLateForADay_GoesToADayItFits()
    {
        var days = Days();
        days = [days[0] with { AvailableMinutes = 720 }, days[1] with { AvailableMinutes = 600 }];
        var market = Place(1) with
        {
            VisitDurationMinutes = 90,
            OpeningHours = Enumerable.Range(0, 7)
                .Select(day => new GenerationOpeningHours((byte)day, new TimeOnly(17, 0), new TimeOnly(23, 0)))
                .ToArray(),
        };

        foreach (var order in new[] { days, [days[0] with { AvailableMinutes = 600 }, days[1] with { AvailableMinutes = 720 }] })
        {
            var split = ChosenPlaceSplitter.Split(order, [market, Place(2), Place(3), Place(4), Place(5)]);

            split[order.Single(day => day.AvailableMinutes == 720).DayNo].Should().Contain(1);
        }
    }

    [Fact]
    public void Split_PlaceThatFitsNoDay_StillGetsAnOpenDay()
    {
        var split = ChosenPlaceSplitter.Split(
            Days().Select(day => day with { AvailableMinutes = 120 }).ToArray(),
            [Place(1) with
            {
                OpeningHours = [new GenerationOpeningHours(2, new TimeOnly(17, 0), new TimeOnly(23, 0))],
            }]);

        split[2].Should().Equal(1);
    }

    [Fact]
    public async Task Rebalance_WhenNothingCanMove_SwapsTwoPlaces()
    {
        // Day 1 cannot hold place 1 and every day is full at two places, so only an exchange helps.
        var result = await ChosenPlaceSplitter.RebalanceAsync(
            ByDay([1, 2], [3, 4]),
            Days(),
            [Place(1), Place(2), Place(3), Place(4)],
            (dayNo, ids, _) => Task.FromResult<DateTimeOffset?>(
                ids.Count > 2 || (dayNo == 1 && ids.Contains(1)) ? null : TripTestData.Now),
            CancellationToken.None);

        result[1].Should().HaveCount(2).And.NotContain(1);
        result[2].Should().HaveCount(2).And.Contain(1);
        result.Values.SelectMany(ids => ids).Should().BeEquivalentTo([1L, 2L, 3L, 4L]);
    }

    [Fact]
    public async Task Rebalance_NeverSwapsAPlaceIntoADayItIsClosed()
    {
        var result = await ChosenPlaceSplitter.RebalanceAsync(
            ByDay([1, 2], [3, 4]),
            Days(),
            [Place(1, 16.05m, 1), Place(2), Place(3), Place(4)],
            (dayNo, ids, _) => Task.FromResult<DateTimeOffset?>(
                ids.Count > 2 || (dayNo == 1 && ids.Contains(1)) ? null : TripTestData.Now),
            CancellationToken.None);

        result[1].Should().Equal(1, 2);
        result[2].Should().Equal(3, 4);
    }

    [Fact]
    public async Task Rebalance_NeverExceedsSix()
    {
        var places = Enumerable.Range(1, 12).Select(id => Place(id)).ToArray();

        var result = await ChosenPlaceSplitter.RebalanceAsync(
            ByDay([1, 2, 3, 4, 5, 6], [7, 8, 9, 10, 11, 12]),
            Days(),
            places,
            (dayNo, ids, _) => Task.FromResult<DateTimeOffset?>(dayNo == 1 && ids.Count > 3 ? null : TripTestData.Now),
            CancellationToken.None);

        result.Values.Should().OnlyContain(ids => ids.Count <= 6);
    }

    [Fact]
    public void Suggestions_NeverShareAPlace_AndRespectDayCapacity()
    {
        var chosen = new[] { Place(1), Place(2) };
        var pool = Enumerable.Range(10, 30).Select(id => Place(id)).ToArray();

        var split = SuggestionSplitter.Split(Days(), ByDay([1, 2], []), chosen, pool, maxCandidatesPerDay: 8);

        split[1].Should().HaveCountLessThanOrEqualTo(6);
        split[2].Should().HaveCountLessThanOrEqualTo(8);
        split.Values.SelectMany(ids => ids).Should().OnlyHaveUniqueItems().And.NotContain([1L, 2L]);
    }

    [Fact]
    public void Suggestions_SkipDaysWherePlaceIsClosed()
    {
        var split = SuggestionSplitter.Split(
            Days(), ByDay([], []), [], [Place(10, 16.05m, 2), Place(11), Place(12)], maxCandidatesPerDay: 8);

        split[1].Should().NotContain(10);
    }

    [Fact]
    public void Suggestions_EveryDayGetsSomePlace()
    {
        var pool = Enumerable.Range(10, 6).Select(id => Place(id, 16.00m + (id * 0.001m))).ToArray();

        var split = SuggestionSplitter.Split(Days(3), ByDay([], [], []), [], pool, maxCandidatesPerDay: 8);

        split.Values.Should().OnlyContain(ids => ids.Count > 0);
    }

    [Fact]
    public void Suggestions_SmallPool_GivesEveryEmptyDayAnOpenPlaceFirst()
    {
        var chosen = new[] { Place(1) };

        var split = SuggestionSplitter.Split(
            Days(3), ByDay([1], [], []), chosen, [Place(10), Place(11)], maxCandidatesPerDay: 8);

        split[2].Should().Equal(10);
        split[3].Should().Equal(11);
    }

    [Fact]
    public void Suggestions_TopRankedCategoryClusteredNearOneDay_EveryDaySharesEveryCategory()
    {
        // The loved category ranks first and sits around one point; everything else sits far away.
        var adventure = Enumerable.Range(10, 10).Select(id => Place(id, 16.00m) with { CategoryName = "Adventure" });
        var history = Enumerable.Range(20, 5).Select(id => Place(id, 16.30m) with { CategoryName = "History" });
        var shopping = Enumerable.Range(30, 5).Select(id => Place(id, 16.30m) with { CategoryName = "Shopping" });

        var split = SuggestionSplitter.Split(
            Days(), ByDay([], []), [], adventure.Concat(history).Concat(shopping).ToArray(), maxCandidatesPerDay: 23);

        foreach (var ids in split.Values)
        {
            ids.Count(id => id is >= 10 and < 20).Should().Be(5);
            ids.Count(id => id is >= 20 and < 30).Should().BeInRange(2, 3);
            ids.Count(id => id >= 30).Should().BeInRange(2, 3);
        }
    }

    [Fact]
    public void Suggestions_GroupedCategories_AreSharedAsOneGroup()
    {
        // Theme and water parks count against the same daily limit as adventure places.
        var parks = new[] { "Adventure", "Theme park", "Water park", "Adventure" }
            .Select((category, index) => Place(10 + index, 16.00m) with { CategoryName = category });
        var history = Enumerable.Range(20, 4).Select(id => Place(id, 16.30m) with { CategoryName = "History" });

        var split = SuggestionSplitter.Split(
            Days(), ByDay([], []), [], parks.Concat(history).ToArray(), maxCandidatesPerDay: 23);

        split.Values.Should().OnlyContain(ids => ids.Count(id => id < 20) == 2 && ids.Count(id => id >= 20) == 2);
    }

    [Fact]
    public void Budget_SplitsRemainderEvenly()
    {
        TripDayBudget.For(900_000m, 0m, [300_000m, 0m, 0m]).Should().Be(500_000m);
    }

    [Fact]
    public void Budget_ExactlyConsumed_ReturnsMinimum()
    {
        TripDayBudget.For(100_000m, 100_000m, [0m]).Should().Be(0.01m);
    }

    [Fact]
    public void Budget_Null_ReturnsNull()
    {
        TripDayBudget.For(null, 0m, [0m]).Should().BeNull();
    }
}