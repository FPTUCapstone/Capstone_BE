using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// UC-10 D4 (2026-12-22): a place the traveler chose may have no known price while a budget is set. It is planned and its
/// price is not counted (clients show "Chưa có giá"). A place the system would suggest without a price stays out.
/// Tuesday 2026-11-10 08:00 in Vietnam; every leg 10 minutes and 5 km.
/// </summary>
public sealed class UnknownPriceChosenPlaceTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static readonly DateTimeOffset Morning = new(2026, 11, 10, 8, 0, 0, TimeSpan.FromHours(7));

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task Generate_PlansTheChosenPlace_AndLeavesOutAnUnpricedSuggestion(SchedulingSolverMode mode)
    {
        var input = Input(
            600,
            100_000m,
            [Poi(1, 60, cost: null), Poi(2, 60, cost: null), Poi(3, 60, cost: 50_000m)],
            mandatory: [1]);

        var result = await new ItineraryGenerationService(
                new FixedRouting(Matrix(3)), new SchedulingGenerationOptions { SolverMode = mode })
            .GenerateAsync(input, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var visits = result.Value.Items.Where(item => item.Kind == ItineraryItemKind.Visit).ToArray();
        visits.Select(item => item.PointOfInterestId).Should().Contain(1L).And.NotContain(2L);
        visits.Single(item => item.PointOfInterestId == 1).EstimatedCost.Should().BeNull();
        result.Value.TotalEstimatedCost.Should().Be(visits.Sum(item => item.EstimatedCost ?? 0m));
    }

    [Fact]
    public async Task GenerateFixedOrder_PlansTheChosenPlace()
    {
        var input = Input(600, 100_000m, [Poi(1, 60, cost: null)], mandatory: [1]);

        var result = await new ItineraryGenerationService(new FixedRouting(Matrix(1)))
            .GenerateFixedOrderAsync(input, [1], CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.TotalEstimatedCost.Should().Be(0m);
    }

    [Fact]
    public async Task KnownPricesOverTheBudget_AreStillRefused()
    {
        var input = Input(600, 40_000m, [Poi(1, 60, cost: null), Poi(2, 60, cost: 50_000m)], mandatory: [1, 2]);

        var result = await new ItineraryGenerationService(new FixedRouting(Matrix(2)))
            .GenerateAsync(input, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task OvertimeDraft_IsMadeForChosenPlacesOfUnknownPrice()
    {
        // Two five-hour visits do not fit six hours; stretched to midnight they do.
        var input = Input(360, 100_000m, [Poi(1, 300, cost: null), Poi(2, 300, cost: null)], mandatory: [1, 2]);

        var outcome = await OvertimeDraft.TryPlanAsync(
            input, new FixedRouting(Matrix(2)), new SchedulingGenerationOptions(), CancellationToken.None);

        outcome.Should().NotBeNull();
        outcome!.UnplacedPoiIds.Should().BeEmpty();
    }

    private static GenerationInput Input(
        int minutes, decimal? budget, IReadOnlyList<GenerationCandidate> places, IReadOnlyList<long> mandatory) =>
        new(Morning, Vietnam, new RoutePoint(16m, 108m), new RoutePoint(16m, 108m), minutes, TransportMode.Motorbike,
            RestPreference.None, budget, places, mandatory);

    private static GenerationCandidate Poi(long id, int minutes, decimal? cost) =>
        new(id, $"Museum {id}", new RoutePoint(16m + id / 100m, 108m), minutes, cost,
            Enumerable.Range(0, 7)
                .Select(day => new GenerationOpeningHours((byte)day, new TimeOnly(0, 0), new TimeOnly(23, 59)))
                .ToArray(),
            CategoryName: "Museum",
            TripMateBaseScore: 0.8m,
            EffectiveDesirabilityScore: 0.8m);

    private static RouteDurationMatrix Matrix(int places)
    {
        var size = places + 2;
        var minutes = new int[size, size];
        var meters = new int[size, size];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                if (row != column)
                {
                    minutes[row, column] = 10;
                    meters[row, column] = 5000;
                }
            }
        }

        return RouteDurationMatrix.Create(minutes, null, meters);
    }

    private sealed class FixedRouting(RouteDurationMatrix matrix) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode mode, CancellationToken token) => Task.FromResult(matrix);
    }
}