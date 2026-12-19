using System.Diagnostics;

using FluentAssertions;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// The places the traveler chose come before the places the system suggests. A suggested rest place on the way costs
/// ten minutes more than a free rest, so it must never be the reason the chosen places do not fit.
/// </summary>
public sealed class ItineraryGenerationServiceSuggestedRestTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    /// <summary>
    /// 90 minutes between two chosen places, 45 from a chosen place to the rest place, 5 to the start and the end:
    /// three places of two hours need 625 minutes with a free rest and 635 with the rest place.
    /// </summary>
    [Fact]
    public async Task ChosenPlacesThatFitOnlyWithAFreeRest_AreNotRefusedBecauseOfARestPlace()
    {
        var result = await new ItineraryGenerationService(new Roads(), new SchedulingGenerationOptions())
            .GenerateAsync(Trip(630));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Where(item => item.Kind == ItineraryItemKind.Visit).Select(item => item.PointOfInterestId)
            .Should().BeEquivalentTo(new long?[] { 1, 2, 3 });
        result.Value.Items.Should().ContainSingle(item => item.Kind == ItineraryItemKind.Rest)
            .Which.PointOfInterestId.Should().BeNull();
    }

    [Fact]
    public async Task ChosenPlacesThatDoNotFitAtAll_AreStillRefused()
    {
        var result = await new ItineraryGenerationService(new Roads(), new SchedulingGenerationOptions())
            .GenerateAsync(Trip(600));

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("planning.constraints_infeasible");
    }

    [Fact]
    public async Task WhenTheRestPlaceFits_ItIsStillUsed()
    {
        var result = await new ItineraryGenerationService(new Roads(), new SchedulingGenerationOptions())
            .GenerateAsync(Trip(700));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Should().Contain(item => item.Kind == ItineraryItemKind.Rest && item.PointOfInterestId == 99);
    }

    [Fact]
    public async Task TheRetryUsesTheMatrixItAlreadyHas()
    {
        var roads = new Roads();

        await new ItineraryGenerationService(roads, new SchedulingGenerationOptions()).GenerateAsync(Trip(630));

        roads.Requests.Should().Be(1);
    }

    /// <summary>
    /// The retry must not change what an old client sees: a failure before the solver is reached keeps its error and its
    /// routing calls. Here the cost of a chosen place is unknown while a budget is set, which is refused before any route
    /// is asked for.
    /// </summary>
    [Fact]
    public async Task AFailureBeforeTheMatrixIsFetched_MakesNoRoutingCallAndIsNotRetried()
    {
        var withRestPlace = await Run(Trip(630) with { BudgetVnd = 1_000_000m }, UnknownCostFor(1));
        var withoutRestPlace = await Run(
            Trip(630, includeRestPlace: false) with { BudgetVnd = 1_000_000m }, UnknownCostFor(1));

        withRestPlace.Result.IsFailure.Should().BeTrue();
        withRestPlace.Result.ErrorCode.Should().Be("planning.constraints_infeasible");
        withRestPlace.Result.ErrorMessage.Should().Be("Có địa điểm đã chọn chưa có giá vé dự kiến nên chưa tính được ngân sách.");
        withRestPlace.RoutingCalls.Should().Be(0);
        withRestPlace.RoutingCalls.Should().Be(withoutRestPlace.RoutingCalls);
        withRestPlace.Result.ErrorMessage.Should().Be(withoutRestPlace.Result.ErrorMessage);
    }

    [Fact]
    public async Task AnInvalidRequest_MakesNoRoutingCallAndIsNotRetried()
    {
        var (result, routingCalls) = await Run(Trip(630) with { AvailableMinutes = 0 });

        result.IsFailure.Should().BeTrue();
        result.ErrorMessage.Should().Be("Yêu cầu lịch trình không hợp lệ.");
        routingCalls.Should().Be(0);
    }

    /// <summary>
    /// A solve that ran out of time proves nothing about the places, so it is reported as a timeout and not tried again:
    /// a second attempt would only double the wait. The hook counts the evaluations the solver starts; the one that
    /// passes the limit ends the attempt.
    /// </summary>
    [Fact]
    public async Task ACspTimeLimit_IsNotRetried_AndKeepsItsErrorCode()
    {
        var evaluations = 0;
        var service = new ItineraryGenerationService(
            new Roads(),
            new SchedulingGenerationOptions
            {
                SolverMode = SchedulingSolverMode.Csp,
                Csp = new CspOptions { TimeLimitMilliseconds = 150 },
            })
        {
            CspBeforeEvaluation = token =>
            {
                evaluations++;
                token.WaitHandle.WaitOne(1000);
            },
        };

        var result = await service.GenerateAsync(Trip(600));

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationTimedOut);
        result.ErrorMessage.Should().Be("Tạo lịch trình mất quá nhiều thời gian. Vui lòng thử lại.");
        evaluations.Should().Be(1);
    }

    [Fact]
    public async Task ARetriedGeneration_RecordsOneSolverOutcome_PerSolverMode()
    {
        foreach (var mode in new[] { SchedulingSolverMode.Heuristic, SchedulingSolverMode.Csp })
        {
            var outcomes = new List<string?>();
            using var parent = new Activity(nameof(ARetriedGeneration_RecordsOneSolverOutcome_PerSolverMode)).Start();
            using var listener = Listen(parent.TraceId, outcomes);

            var result = await new ItineraryGenerationService(
                    new Roads(), new SchedulingGenerationOptions { SolverMode = mode })
                .GenerateAsync(Trip(630));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            outcomes.Should().ContainSingle($"the rescued {mode} generation records its own outcome only");
            outcomes.Single().Should().NotBe(SchedulingSolverOutcomes.Infeasible);
        }
    }

    [Fact]
    public async Task ARetriedGenerationThatStillFails_RecordsOneInfeasibleOutcome()
    {
        var outcomes = new List<string?>();
        using var parent = new Activity(nameof(ARetriedGenerationThatStillFails_RecordsOneInfeasibleOutcome)).Start();
        using var listener = Listen(parent.TraceId, outcomes);

        var result = await new ItineraryGenerationService(new Roads(), new SchedulingGenerationOptions())
            .GenerateAsync(Trip(600));

        result.IsFailure.Should().BeTrue();
        outcomes.Should().Equal(SchedulingSolverOutcomes.Infeasible);
    }

    [Fact]
    public async Task ATimeLimitFailure_RecordsItsOwnOutcome()
    {
        var outcomes = new List<string?>();
        using var parent = new Activity(nameof(ATimeLimitFailure_RecordsItsOwnOutcome)).Start();
        using var listener = Listen(parent.TraceId, outcomes);

        var result = await new ItineraryGenerationService(
                new Roads(),
                new SchedulingGenerationOptions
                {
                    SolverMode = SchedulingSolverMode.Csp,
                    Csp = new CspOptions { TimeLimitMilliseconds = 0 },
                })
            .GenerateAsync(Trip(600));

        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationTimedOut);
        outcomes.Should().Equal(SchedulingSolverOutcomes.CspTimeLimitWithoutPlan);
    }

    /// <summary>
    /// With no rest place in the pool there is nothing to retry: an ordinary no-fit request is the 422 it always was,
    /// with one routing call, one solver run and one recorded outcome.
    /// </summary>
    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task ANoFitWithoutARestPlaceInThePool_IsNotRetried(SchedulingSolverMode mode)
    {
        await AssertSingleAttemptNoFit(Trip(600, includeRestPlace: false), mode);
    }

    /// <summary>
    /// Without chosen places there is nothing to rescue and the solver always has a plan (an empty one at worst), so no
    /// failure is reachable; the gate still must not run anything twice.
    /// </summary>
    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task WithoutChosenPlaces_TheSolverRunsOnce(SchedulingSolverMode mode)
    {
        var roads = new Roads();
        var outcomes = new List<string?>();
        using var parent = new Activity(nameof(WithoutChosenPlaces_TheSolverRunsOnce)).Start();
        using var listener = Listen(parent.TraceId, outcomes);

        var result = await new ItineraryGenerationService(roads, new SchedulingGenerationOptions { SolverMode = mode })
            .GenerateAsync(Trip(600) with { MandatoryPoiIds = [] });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        roads.Requests.Should().Be(1);
        outcomes.Should().ContainSingle();
    }

    /// <summary>
    /// When the retry also fails, it reads the matrix the first attempt fetched: no new routing call, and the two attempts
    /// together record one outcome.
    /// </summary>
    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task ARetryThatAlsoFails_MakesNoNewRoutingCall_AndRecordsOneOutcome(SchedulingSolverMode mode)
    {
        await AssertSingleAttemptNoFit(Trip(600), mode);
    }

    private static async Task AssertSingleAttemptNoFit(GenerationInput input, SchedulingSolverMode mode)
    {
        var roads = new Roads();
        var outcomes = new List<string?>();
        using var parent = new Activity(nameof(AssertSingleAttemptNoFit)).Start();
        using var listener = Listen(parent.TraceId, outcomes);

        var result = await new ItineraryGenerationService(roads, new SchedulingGenerationOptions { SolverMode = mode })
            .GenerateAsync(input);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("planning.constraints_infeasible");
        roads.Requests.Should().Be(1);
        outcomes.Should().Equal(SchedulingSolverOutcomes.Infeasible);
    }

    private static async Task<(Result<GeneratedItineraryPlan> Result, int RoutingCalls)> Run(
        GenerationInput input, Func<GenerationInput, GenerationInput>? change = null)
    {
        var roads = new Roads();
        var result = await new ItineraryGenerationService(roads, new SchedulingGenerationOptions())
            .GenerateAsync(change is null ? input : change(input));
        return (result, roads.Requests);
    }

    private static Func<GenerationInput, GenerationInput> UnknownCostFor(long poiId) => input => input with
    {
        Candidates = input.Candidates
            .Select(candidate => candidate.Id == poiId ? candidate with { EstimatedVisitCost = null } : candidate)
            .ToArray(),
    };

    private static ActivityListener Listen(ActivityTraceId traceId, List<string?> outcomes)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SchedulingSolverDiagnostics.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.TraceId == traceId
                ? ActivitySamplingResult.AllDataAndRecorded
                : ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == traceId && activity.OperationName == SchedulingSolverDiagnostics.OutcomeActivityName)
                {
                    outcomes.Add(activity.GetTagItem("solver.outcome") as string);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static GenerationInput Trip(int availableMinutes, bool includeRestPlace = true)
    {
        GenerationCandidate[] places =
        [
            Poi(1, 120, "Museum"), Poi(2, 120, "Museum"), Poi(3, 120, "Museum"),
            .. includeRestPlace ? [Poi(99, 30, "Rest area")] : Array.Empty<GenerationCandidate>(),
        ];
        return new GenerationInput(
            new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.FromHours(7)).ToUniversalTime(),
            Vietnam,
            new RoutePoint(16m, 108m),
            new RoutePoint(16m, 108m),
            availableMinutes,
            TransportMode.Motorbike,
            RestPreference.Auto,
            null,
            places,
            [1, 2, 3]);
    }

    private static GenerationCandidate Poi(long id, int visitMinutes, string category) =>
        new(id, $"Place {id}", new RoutePoint(16m + (id / 100m), 108m, id), visitMinutes, 60_000m,
            [new GenerationOpeningHours(2, new TimeOnly(0, 0), new TimeOnly(23, 59))], CategoryName: category);

    private sealed class Roads : IRouteDurationProvider
    {
        public int Requests { get; private set; }

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode transportMode, CancellationToken cancellationToken)
        {
            Requests++;
            var durations = new int[points.Count, points.Count];
            for (var from = 0; from < points.Count; from++)
            {
                for (var to = 0; to < points.Count; to++)
                {
                    durations[from, to] = points[from] == points[to] ? 0
                        : points[from].PoiId is null || points[to].PoiId is null ? 5
                        : points[from].PoiId == 99 || points[to].PoiId == 99 ? 45
                        : 90;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations));
        }
    }
}