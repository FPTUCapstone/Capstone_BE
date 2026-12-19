using FluentAssertions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// QA 2026-12-18, BUG-02 and BUG-11. The spare minutes of a leg follow its distance (0 m: none, under 1 km: 5, else the
/// configured buffer), and a rest only comes between two visits. Every plan starts at 08:00 in Vietnam.
/// </summary>
public sealed class TransitionBufferTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static readonly DateTimeOffset Morning = new(2026, 11, 10, 8, 0, 0, TimeSpan.FromHours(7));

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 105, 5)]
    [InlineData(3, 999, 5)]
    [InlineData(3, 1000, 15)]
    [InlineData(20, 9000, 15)]
    [InlineData(7, 0, 15)] // Minutes without metres: the distance is unknown, so the full buffer stays.
    public void LegBuffer_FollowsTheDistance(int minutes, int meters, int expected)
    {
        var matrix = RouteDurationMatrix.Create(new[,] { { 0, minutes }, { minutes, 0 } }, null, new[,] { { 0, meters }, { meters, 0 } });

        matrix.BufferMinutes(0, 1, 15).Should().Be(expected);
    }

    [Fact]
    public void LegBuffer_WithoutDistances_IsTheConfiguredOne_AndNeverMoreThanIt()
    {
        RouteDurationMatrix.Create(new[,] { { 0, 4 }, { 4, 0 } }).BufferMinutes(0, 1, 15).Should().Be(15);
        RouteDurationMatrix.Create(new[,] { { 0, 4 }, { 4, 0 } }, null, new[,] { { 0, 500 }, { 500, 0 } })
            .BufferMinutes(0, 1, 2).Should().Be(2);
    }

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic, true)]
    [InlineData(SchedulingSolverMode.Heuristic, false)]
    [InlineData(SchedulingSolverMode.Csp, true)]
    public async Task EveryPlanner_GivesNearStopsAShortBuffer(SchedulingSolverMode mode, bool optimize)
    {
        // The trip starts and ends at the first place (0 m); the second is 300 m away, 2 minutes.
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, 60), Poi(2, 60)], (from, to) => (from, to) switch
        {
            (0, 1) or (1, 0) or (1, 3) or (3, 1) or (0, 3) or (3, 0) => (0, 0),
            _ => (2, 300),
        });

        var plan = await Generate(input, matrix, mode, optimize);

        string.Join(", ", Timeline(plan)).Should().BeOneOf(
            "Visit 1 08:00-09:00, Visit 2 09:07-10:07",
            "Visit 2 08:07-09:07, Visit 1 09:14-10:14");
        plan.TotalDurationMinutes.Should().Be(134);
    }

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic, true, RestPreference.Auto)]
    [InlineData(SchedulingSolverMode.Heuristic, false, RestPreference.Auto)]
    [InlineData(SchedulingSolverMode.Csp, true, RestPreference.Auto)]
    [InlineData(SchedulingSolverMode.Heuristic, true, RestPreference.Frequent)]
    [InlineData(SchedulingSolverMode.Csp, true, RestPreference.Frequent)]
    public async Task LastVisit_IsNeverFollowedByARest(SchedulingSolverMode mode, bool optimize, RestPreference rest)
    {
        var (input, matrix) = Scenario(rest, [Poi(1, 100), Poi(2, 100)], (_, _) => (5, 5000));

        var plan = await Generate(input, matrix, mode, optimize);

        plan.Items.OrderBy(item => item.SequenceNo).Last().Kind.Should().Be(ItineraryItemKind.Visit);
    }

    [Fact]
    public async Task RestBetweenTwoVisits_IsKept()
    {
        var (input, matrix) = Scenario(RestPreference.Auto, [Poi(1, 180), Poi(2, 60)], (_, _) => (5, 5000));

        var plan = (await new ItineraryGenerationService(new FixedRouting(matrix))
            .GenerateFixedOrderAsync(input, [1, 2], CancellationToken.None)).Value;

        Timeline(plan).Should().Equal("Visit 1 08:15-11:15", "Rest 11:15-11:45", "Visit 2 12:00-13:00");
    }

    private static async Task<GeneratedItineraryPlan> Generate(
        GenerationInput input, RouteDurationMatrix matrix, SchedulingSolverMode mode, bool optimize)
    {
        var result = await new ItineraryGenerationService(
                new FixedRouting(matrix),
                new SchedulingGenerationOptions { SolverMode = mode, EnableOptionalRouteOptimization = optimize })
            .GenerateAsync(input, CancellationToken.None);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        return result.Value;
    }

    private static string[] Timeline(GeneratedItineraryPlan plan) =>
        plan.Items.OrderBy(item => item.SequenceNo).Select(item =>
        {
            var name = item.Kind == ItineraryItemKind.Visit ? $"Visit {item.PointOfInterestId}" : "Rest";
            return $"{name} {Local(item.PlannedArrivalUtc):hh\\:mm}-{Local(item.PlannedDepartureUtc):hh\\:mm}";
        }).ToArray();

    private static TimeSpan Local(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Vietnam).TimeOfDay;

    private static (GenerationInput Input, RouteDurationMatrix Matrix) Scenario(
        RestPreference rest,
        IReadOnlyList<GenerationCandidate> pois,
        Func<int, int, (int Minutes, int Meters)> leg)
    {
        var size = pois.Count + 2;
        var minutes = new int[size, size];
        var meters = new int[size, size];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                if (row != column)
                {
                    (minutes[row, column], meters[row, column]) = leg(row, column);
                }
            }
        }

        var input = new GenerationInput(
            Morning, Vietnam, new RoutePoint(16m, 108m), new RoutePoint(16m, 108m), 600, TransportMode.Motorbike, rest,
            null, pois, pois.Select(poi => poi.Id).ToArray());
        return (input, RouteDurationMatrix.Create(minutes, null, meters));
    }

    private static GenerationCandidate Poi(long id, int minutes) =>
        new(id, $"Museum {id}", new RoutePoint(16m, 108m), minutes, 0m,
            Enumerable.Range(0, 7)
                .Select(day => new GenerationOpeningHours((byte)day, new TimeOnly(0, 0), new TimeOnly(23, 59)))
                .ToArray(),
            CategoryName: "Museum");

    private sealed class FixedRouting(RouteDurationMatrix matrix) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode mode, CancellationToken token) => Task.FromResult(matrix);
    }
}