using FluentAssertions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// The legacy baseline is built for every order of the chosen places (720 for six), so the evaluator runs it makes when
/// lunch applies must count against the optimizer's evaluation budget like every other run.
/// </summary>
public sealed class LunchBreakBudgetTests
{
    private const int MandatoryCount = 6;
    private const int OptionalCount = 40;

    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static readonly DateTimeOffset Morning = new(2026, 11, 10, 8, 0, 0, TimeSpan.FromHours(7));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Optimize_WithSixChosenAndFortyOptionalPlaces_StaysWithinTheEvaluationBudget(bool lunchBreak)
    {
        var options = new SchedulingGenerationOptions();
        var (input, matrix, candidates) = Scenario(lunchBreak);
        var evaluator = new ItineraryScheduleEvaluator(options);
        var indices = candidates.Select((candidate, index) => (candidate.Id, index)).ToDictionary(x => x.Id, x => x.index + 1);

        var result = new OptionalRouteOptimizer(evaluator, options)
            .Optimize(input, candidates.Take(MandatoryCount).ToArray(), matrix, candidates, indices);

        result.Should().NotBeNull();
        // Each seed's starting run has never been budgeted; nothing else may run beyond the limit.
        evaluator.EvaluationCount.Should().BeLessThanOrEqualTo(options.MaxRouteEvaluations + options.MaxRouteOptimizationSeeds);
        result!.EvaluationsCount.Should().BeLessThanOrEqualTo(options.MaxRouteEvaluations);
    }

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic, true)]
    [InlineData(SchedulingSolverMode.Heuristic, false)]
    [InlineData(SchedulingSolverMode.Csp, true)]
    public async Task WhenTheBudgetIsHit_ThePlanPassesTheValidator_AndKeepsTheLunchBreak(SchedulingSolverMode mode, bool optimize)
    {
        // A tiny budget is exhausted by the baselines; the plan returned is still one the evaluator built and verified.
        var options = new SchedulingGenerationOptions
        {
            SolverMode = mode,
            EnableOptionalRouteOptimization = optimize,
            MaxRouteEvaluations = 100,
        };
        var (input, matrix, _) = Scenario(lunchBreak: true);

        var result = await new ItineraryGenerationService(new FixedRouting(matrix), options)
            .GenerateAsync(input, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Where(item => item.Kind == ItineraryItemKind.Visit && item.IsMandatory)
            .Select(item => item.PointOfInterestId!.Value)
            .Should().BeEquivalentTo(Enumerable.Range(1, MandatoryCount).Select(id => (long)id));
        var lunch = result.Value.Items.Should().ContainSingle(item => item.RecommendationReason == RestStopReasons.LunchCode).Subject;
        var local = TimeZoneInfo.ConvertTime(lunch.PlannedArrivalUtc, Vietnam).TimeOfDay;
        local.Should().BeGreaterThanOrEqualTo(TimeSpan.FromHours(11)).And.BeLessThanOrEqualTo(TimeSpan.FromHours(13));
    }

    private static (GenerationInput Input, RouteDurationMatrix Matrix, GenerationCandidate[] Candidates) Scenario(bool lunchBreak)
    {
        var candidates = Enumerable.Range(1, MandatoryCount + OptionalCount)
            .Select(id => new GenerationCandidate(
                id, $"Museum {id}", new RoutePoint(16m, 108m), 45, 10_000m,
                Enumerable.Range(0, 7).Select(day => new GenerationOpeningHours((byte)day, new TimeOnly(0, 0), new TimeOnly(23, 59))).ToArray(),
                CategoryName: "Museum"))
            .ToArray();
        var size = candidates.Length + 2;
        var legs = new int[size, size];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                legs[row, column] = row == column ? 0 : 5;
            }
        }

        var input = new GenerationInput(
            Morning, Vietnam, new RoutePoint(16m, 108m), new RoutePoint(16m, 108m), 540, TransportMode.Motorbike,
            RestPreference.None, null, candidates, candidates.Take(MandatoryCount).Select(c => c.Id).ToArray(),
            LunchBreak: lunchBreak);
        return (input, RouteDurationMatrix.Create(legs), candidates);
    }

    private sealed class FixedRouting(RouteDurationMatrix matrix) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode mode, CancellationToken token) => Task.FromResult(matrix);
    }
}