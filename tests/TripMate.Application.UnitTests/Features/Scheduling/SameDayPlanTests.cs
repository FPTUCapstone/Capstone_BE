using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// UC-10 D1 (2026-12-22): a window of at most 16 hours is a day plan. Every stop is on the local date the plan starts; a
/// stop never waits for the next morning. Longer legacy windows keep waiting for the next open day.
/// Tuesday 2026-11-10 in Vietnam.
/// </summary>
public sealed class SameDayPlanTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static readonly DateTimeOffset Evening = new(2026, 11, 10, 20, 0, 0, TimeSpan.FromHours(7));

    [Fact]
    public void Align_DayPlan_DoesNotWaitForTomorrow()
    {
        var input = Input(Evening, SchedulingRequest.MaxNewTripMinutes, [DayPlace(1)]);

        ItineraryScheduleEvaluator.AlignToOpeningHours(Evening.AddMinutes(20), DayPlace(1), input)
            .Should().Be(DateTimeOffset.MinValue);
    }

    [Fact]
    public void Align_LongerWindow_StillWaitsForTomorrow()
    {
        var input = Input(Evening, 48 * 60, [DayPlace(1)]);

        ItineraryScheduleEvaluator.AlignToOpeningHours(Evening.AddMinutes(20), DayPlace(1), input)
            .Should().Be(new DateTimeOffset(2026, 11, 11, 8, 0, 0, TimeSpan.FromHours(7)));
    }

    [Fact]
    public void Evaluate_DayPlan_WithOnlyTomorrowOpenings_HasNoPlan()
    {
        var input = Input(Evening, SchedulingRequest.MaxNewTripMinutes, [DayPlace(1)]);
        var candidates = input.Candidates.ToArray();

        var schedule = new ItineraryScheduleEvaluator().Evaluate(input, candidates, Matrix(1), candidates, Indices(candidates));

        schedule.Should().BeNull();
    }

    [Fact]
    public void RoutingModel_DayPlan_AgreesWithTheEvaluator()
    {
        var input = Input(Evening, SchedulingRequest.MaxNewTripMinutes, [DayPlace(1)]);
        var candidates = input.Candidates.ToArray();
        var context = RoutingContext.Create(
            input, Matrix(1), candidates, Indices(candidates), new SchedulingGenerationOptions(), new MiniRoutingOptions(),
            reserveRestTime: false);

        context.StartAt(0, arrival: 20).Should().Be(RoutingContext.Infeasible);
        // Midnight is 240 model minutes after the 20:00 start: no window lies on the next day.
        context.OpenWindows(0).Should().OnlyContain(window => window.Close <= 240);
    }

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task Generate_DayPlanStartingInTheEvening_KeepsOnlyPlacesOpenThatEvening(SchedulingSolverMode mode)
    {
        var night = DayPlace(2) with
        {
            Name = "Night market",
            OpeningHours = EveryDay(new TimeOnly(18, 0), new TimeOnly(23, 0)),
        };
        var input = Input(Evening, SchedulingRequest.MaxNewTripMinutes, [DayPlace(1), night]);

        var result = await new ItineraryGenerationService(
                new FixedRouting(Matrix(2)),
                new SchedulingGenerationOptions { SolverMode = mode })
            .GenerateAsync(input, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var visits = result.Value.Items.Where(item => item.Kind == ItineraryItemKind.Visit).ToArray();
        visits.Select(item => item.PointOfInterestId).Should().Equal(2L);
        visits.Should().OnlyContain(item =>
            TimeZoneInfo.ConvertTime(item.PlannedArrivalUtc, Vietnam).Date == Evening.Date);
    }

    private static GenerationInput Input(DateTimeOffset start, int minutes, IReadOnlyList<GenerationCandidate> places) =>
        new(start, Vietnam, new RoutePoint(16m, 108m), new RoutePoint(16m, 108m), minutes, TransportMode.Motorbike,
            RestPreference.None, null, places, []);

    private static GenerationCandidate DayPlace(long id) =>
        new(id, $"Museum {id}", new RoutePoint(16m, 108m), 60, 0m, EveryDay(new TimeOnly(8, 0), new TimeOnly(17, 0)),
            CategoryName: "Museum");

    private static GenerationOpeningHours[] EveryDay(TimeOnly open, TimeOnly close) =>
        Enumerable.Range(0, 7).Select(day => new GenerationOpeningHours((byte)day, open, close)).ToArray();

    /// <summary>Every leg 10 minutes and 5 km, so the configured buffer applies.</summary>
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

    private static Dictionary<long, int> Indices(IReadOnlyList<GenerationCandidate> candidates) =>
        candidates.Select((candidate, index) => (candidate.Id, index + 1)).ToDictionary(pair => pair.Id, pair => pair.Item2);

    private sealed class FixedRouting(RouteDurationMatrix matrix) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode mode, CancellationToken token) => Task.FromResult(matrix);
    }
}