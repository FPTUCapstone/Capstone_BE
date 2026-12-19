using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Application.UnitTests.Features.Scheduling.Fixtures;
using TripMate.Domain.Constants;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

public sealed class ItineraryScheduleEvaluatorTests
{
    private readonly ItineraryScheduleEvaluator _evaluator = new();

    [Fact]
    public void Evaluate_WithValidSequence_CalculatesConsistentTimelineAndObjective()
    {
        var (input, matrix) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var matrixCandidates = input.Candidates.ToArray();
        var indexMap = matrixCandidates.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);

        var sequence = new[] { matrixCandidates[0], matrixCandidates[1] }; // 101, 102

        var evaluated = _evaluator.Evaluate(input, sequence, matrix, matrixCandidates, indexMap);

        evaluated.Should().NotBeNull();
        evaluated!.VisitPoiIds.Should().Equal(101L, 102L);
        evaluated.Plan.Items.Where(it => it.Kind == ItineraryItemKind.Visit).Select(it => it.PointOfInterestId).Should().Equal(101L, 102L);
        evaluated.TotalMatrixTravelMinutes.Should().Be(matrix.GetMinutes(0, 1) + matrix.GetMinutes(1, 2) + matrix.GetMinutes(2, 5));
        evaluated.TotalEstimatedCost.Should().Be(40_000m);
    }

    [Fact]
    public void Evaluate_WhenEndBeyondHorizon_ReturnsNull()
    {
        var (input, matrix) = OptionalRouteOptimizationScenarios.CreateZigzagScenario(availableMinutes: 60); // 60 minutes is not enough for 101 + 102
        var matrixCandidates = input.Candidates.ToArray();
        var indexMap = matrixCandidates.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);

        var sequence = new[] { matrixCandidates[0], matrixCandidates[1] };

        var evaluated = _evaluator.Evaluate(input, sequence, matrix, matrixCandidates, indexMap);

        evaluated.Should().BeNull();
    }

    [Fact]
    public void Evaluate_WhenCostExceedsBudget_ReturnsNull()
    {
        var (input, matrix) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var inputWithTightBudget = input with { BudgetVnd = 25_000m }; // Each mandatory POI costs 20_000m, total 40_000m > 25_000m
        var matrixCandidates = input.Candidates.ToArray();
        var indexMap = matrixCandidates.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);

        var sequence = new[] { matrixCandidates[0], matrixCandidates[1] };

        var evaluated = _evaluator.Evaluate(inputWithTightBudget, sequence, matrix, matrixCandidates, indexMap);

        evaluated.Should().BeNull();
    }

    [Fact]
    public void Evaluate_WhenOpeningHoursViolated_ReturnsNull()
    {
        var closedCandidate = OptionalRouteOptimizationScenarios.CreateCandidate(
            id: 999,
            name: "Closed",
            visitDurationMinutes: 60,
            cost: 10_000m,
            effectiveDesirabilityScore: 0.8m,
            openingHours: [new GenerationOpeningHours(2, new TimeOnly(1, 0), new TimeOnly(1, 30))]); // Closed by arrival time

        var (input, matrix) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var candidatesWithClosed = input.Candidates.Append(closedCandidate).ToArray();
        var matrixWithClosed = RouteDurationMatrix.Create(new int[matrix.PointCount + 1, matrix.PointCount + 1]);
        var indexMap = candidatesWithClosed.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);

        var sequence = new[] { closedCandidate };

        var evaluated = _evaluator.Evaluate(input, sequence, matrixWithClosed, candidatesWithClosed, indexMap);

        evaluated.Should().BeNull();
    }

    [Fact]
    public void Evaluate_WhenCancelled_ThrowsOperationCanceledException()
    {
        var (input, matrix) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var matrixCandidates = input.Candidates.ToArray();
        var indexMap = matrixCandidates.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => _evaluator.Evaluate(input, [matrixCandidates[0]], matrix, matrixCandidates, indexMap, cts.Token);

        act.Should().Throw<OperationCanceledException>();
    }

    [Theory]
    [InlineData("Food & Drink")]
    [InlineData("food & drink")]
    [InlineData("FOOD & DRINK")]
    [InlineData("cafe")]
    [InlineData("restaurant")]
    [InlineData("coffee shop")]
    public void IsRestCategory_WithFoodAndDrinkOrLegacyAliases_ReturnsTrue(string category)
    {
        ItineraryScheduleEvaluator.IsRestCategory(category).Should().BeTrue();
    }

    [Fact]
    public void RoutingContext_WhenFoodAndDrinkPoiIsNotMandatory_ExcludesItFromNodes()
    {
        var (input, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var foodCandidate = OptionalRouteOptimizationScenarios.CreateCandidate(999, "Quan An", 45, 50_000m, 0.9m) with
        {
            CategoryName = PoiCategoryNames.FoodAndDrink
        };
        var candidates = input.Candidates.Append(foodCandidate).ToArray();
        var indexMap = candidates.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);
        var matrixWithFood = RouteDurationMatrix.Create(new int[candidates.Length + 2, candidates.Length + 2]);

        var options = new SchedulingGenerationOptions();
        var ctx = RoutingContext.Create(input, matrixWithFood, candidates, indexMap, options, options.MiniRouting);

        ctx.Nodes.Select(n => n.Candidate.Id).Should().NotContain(999L);
    }

    [Fact]
    public void RoutingContext_WhenFoodAndDrinkPoiIsMandatory_IncludesItInNodes()
    {
        var (input, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var foodCandidate = OptionalRouteOptimizationScenarios.CreateCandidate(999, "Quan An", 45, 50_000m, 0.9m) with
        {
            CategoryName = PoiCategoryNames.FoodAndDrink
        };
        var candidates = input.Candidates.Append(foodCandidate).ToArray();
        var indexMap = candidates.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);
        var matrixWithFood = RouteDurationMatrix.Create(new int[candidates.Length + 2, candidates.Length + 2]);
        var inputWithMandatoryFood = input with
        {
            MandatoryPoiIds = input.MandatoryPoiIds.Append(999L).ToArray()
        };

        var options = new SchedulingGenerationOptions();
        var ctx = RoutingContext.Create(inputWithMandatoryFood, matrixWithFood, candidates, indexMap, options, options.MiniRouting);

        ctx.Nodes.Select(n => n.Candidate.Id).Should().Contain(999L);
        ctx.Nodes.Single(n => n.Candidate.Id == 999L).IsMandatory.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_WhenRestNeeded_SelectsFoodAndDrinkCandidateAsRestStop()
    {
        var (baseInput, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var c101 = OptionalRouteOptimizationScenarios.CreateCandidate(101, "Stop 1", visitDurationMinutes: 160, cost: 20_000m, effectiveDesirabilityScore: 1.0m);
        var c102 = OptionalRouteOptimizationScenarios.CreateCandidate(102, "Stop 2", visitDurationMinutes: 60, cost: 20_000m, effectiveDesirabilityScore: 1.0m);
        var restCandidate = OptionalRouteOptimizationScenarios.CreateCandidate(888, "Rest Stop", visitDurationMinutes: 30, cost: 20_000m, effectiveDesirabilityScore: 0.5m) with
        {
            CategoryName = PoiCategoryNames.FoodAndDrink
        };
        var candidates = new[] { c101, c102, restCandidate };
        var indexMap = candidates.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);
        var matrix = RouteDurationMatrix.Create(new int[candidates.Length + 2, candidates.Length + 2]);

        var inputWithRest = baseInput with
        {
            AvailableMinutes = 600,
            Candidates = candidates,
            MandatoryPoiIds = [101L, 102L],
            RestPreference = RestPreference.Auto
        };

        var sequence = new[] { c101, c102 };
        var evaluated = _evaluator.Evaluate(inputWithRest, sequence, matrix, candidates, indexMap);

        evaluated.Should().NotBeNull();
        evaluated!.Plan.Items.Should().Contain(it => it.Kind == ItineraryItemKind.Rest && it.PointOfInterestId == 888L);
    }

    [Theory]
    [InlineData("Theme park")]
    [InlineData("Park")]
    [InlineData("Beach")]
    [InlineData("Natural attraction")]
    [InlineData("Water park")]
    public void RoutingContext_WhenShelteredOutdoorPoiIsOptional_IncludesItInNodes(string category)
    {
        var (input, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var sheltered = OptionalRouteOptimizationScenarios.CreateCandidate(999, "Sheltered", 90, 50_000m, 0.9m) with
        {
            CategoryName = category,
            HasShelter = true,
        };
        var candidates = input.Candidates.Append(sheltered).ToArray();
        var indexMap = candidates.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);
        var matrix = RouteDurationMatrix.Create(new int[candidates.Length + 2, candidates.Length + 2]);

        var options = new SchedulingGenerationOptions();
        var ctx = RoutingContext.Create(input, matrix, candidates, indexMap, options, options.MiniRouting);

        ctx.Nodes.Select(n => n.Candidate.Id).Should().Contain(999L);
        ItineraryScheduleEvaluator.IsQualifiedRestCandidate(sheltered).Should().BeFalse("a sheltered attraction is a place to visit, not a rest stop");
        ItineraryScheduleEvaluator.IsRestOnlyCandidate(sheltered).Should().BeFalse();
    }

    [Theory]
    [InlineData(RestPreference.Auto, false)]
    [InlineData(RestPreference.Frequent, true)]
    public void Evaluate_AfterDining_NeverReusesTheMealAsAnAutomaticRest(RestPreference preference, bool needsLaterRest)
    {
        var (baseInput, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var visitedCafe = OptionalRouteOptimizationScenarios.CreateCandidate(1, "Cafe the traveler added", visitDurationMinutes: 160, cost: 20_000m, effectiveDesirabilityScore: 1.0m) with
        {
            CategoryName = PoiCategoryNames.FoodAndDrink,
            HasShelter = true,
        };
        var museum = OptionalRouteOptimizationScenarios.CreateCandidate(2, "Museum", visitDurationMinutes: 150, cost: 20_000m, effectiveDesirabilityScore: 1.0m);
        var cafe = OptionalRouteOptimizationScenarios.CreateCandidate(3, "Cafe", visitDurationMinutes: 30, cost: 20_000m, effectiveDesirabilityScore: 0.5m) with
        {
            CategoryName = PoiCategoryNames.FoodAndDrink,
        };
        var last = OptionalRouteOptimizationScenarios.CreateCandidate(4, "Park", visitDurationMinutes: 30, cost: 20_000m, effectiveDesirabilityScore: 1.0m);
        var candidates = new[] { visitedCafe, museum, cafe, last };
        var indexMap = candidates.Select((c, i) => new { c.Id, Index = i + 1 }).ToDictionary(x => x.Id, x => x.Index);
        var minutes = new int[6, 6];
        for (var from = 0; from < 6; from++)
        {
            for (var to = 0; to < 6; to++)
            {
                minutes[from, to] = from == to ? 0 : 10;
            }
        }

        var matrix = RouteDurationMatrix.Create(minutes);
        var input = baseInput with
        {
            AvailableMinutes = 600,
            Candidates = candidates,
            MandatoryPoiIds = [2L],
            RestPreference = preference,
        };

        // Dining satisfies Auto rest. Frequent may need a later rest, but must never reuse the explicit meal POI.
        var evaluated = _evaluator.Evaluate(input, [visitedCafe, museum, last], matrix, candidates, indexMap);

        evaluated.Should().NotBeNull();
        evaluated!.Plan.Items.Any(it => it.Kind == ItineraryItemKind.Rest).Should().Be(needsLaterRest);
        evaluated.Plan.Items.Should().NotContain(it => it.Kind == ItineraryItemKind.Rest && it.PointOfInterestId == 1L);
        if (needsLaterRest)
        {
            evaluated.Plan.Items.Single(it => it.Kind == ItineraryItemKind.Rest).PointOfInterestId.Should().Be(3L);
        }
        var validate = () => new GeneratedItineraryInvariantValidator().Validate(input, matrix, candidates, evaluated.Plan);
        validate.Should().NotThrow();
    }

    [Fact]
    public void Evaluate_PopulatesInitialAndReturnBoundaryLegs_WithDurationDistanceAndMode()
    {
        var (baseInput, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var stop1 = OptionalRouteOptimizationScenarios.CreateCandidate(101, "Stop 1", 60, 20_000m, 1.0m);
        var stop2 = OptionalRouteOptimizationScenarios.CreateCandidate(102, "Stop 2", 60, 20_000m, 0.9m);
        var candidates = new[] { stop1, stop2 };
        var indexMap = new Dictionary<long, int> { [101L] = 1, [102L] = 2 };
        // Matrix: 0=Start, 1=Stop1, 2=Stop2, 3=End
        var minutes = new int[,]
        {
            { 0, 12, 25, 30 },
            { 14, 0, 9, 20 },
            { 22, 11, 0, 17 },
            { 28, 19, 16, 0 },
        };
        var meters = new int[,]
        {
            { 0, 4_200, 9_500, 11_000 },
            { 4_500, 0, 3_100, 7_200 },
            { 8_800, 3_400, 0, 6_150 },
            { 10_500, 7_000, 5_900, 0 },
        };
        var matrix = RouteDurationMatrix.Create(minutes, unreachable: null, meters: meters);
        var input = baseInput with
        {
            TransportMode = TransportMode.Car,
            Candidates = candidates,
            MandatoryPoiIds = [101L, 102L],
            RestPreference = RestPreference.None,
        };

        var evaluated = _evaluator.Evaluate(input, [stop1, stop2], matrix, candidates, indexMap);

        evaluated.Should().NotBeNull();
        evaluated!.Plan.InitialLeg.Should().Be(new GeneratedBoundaryLeg(12, 4_200, TransportMode.Car));
        evaluated.Plan.ReturnLeg.Should().Be(new GeneratedBoundaryLeg(17, 6_150, TransportMode.Car));
        var lastItem = evaluated.Plan.Items.Last();
        lastItem.TravelDurationToNextMinutes.Should().BeNull();
        lastItem.TravelDistanceToNextMeters.Should().BeNull();
        lastItem.TransportModeToNext.Should().BeNull();
    }

    [Fact]
    public void Evaluate_WhenMatrixHasNullMeters_PopulatesBoundaryLegsWithNullDistance()
    {
        var (baseInput, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var stop1 = OptionalRouteOptimizationScenarios.CreateCandidate(101, "Stop 1", 60, 20_000m, 1.0m);
        var candidates = new[] { stop1 };
        var indexMap = new Dictionary<long, int> { [101L] = 1 };
        var minutes = new int[,]
        {
            { 0, 8, 10 },
            { 9, 0, 14 },
            { 10, 13, 0 },
        };
        var matrix = RouteDurationMatrix.Create(minutes);
        var input = baseInput with
        {
            TransportMode = TransportMode.Motorbike,
            Candidates = candidates,
            MandatoryPoiIds = [101L],
            RestPreference = RestPreference.None,
        };

        var evaluated = _evaluator.Evaluate(input, [stop1], matrix, candidates, indexMap);

        evaluated.Should().NotBeNull();
        evaluated!.Plan.InitialLeg.Should().Be(new GeneratedBoundaryLeg(8, null, TransportMode.Motorbike));
        evaluated.Plan.ReturnLeg.Should().Be(new GeneratedBoundaryLeg(14, null, TransportMode.Motorbike));
    }

    [Fact]
    public void Evaluate_WhenEndpointsAreColocated_PopulatesZeroMinuteBoundaryLegs()
    {
        var (baseInput, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var stop1 = OptionalRouteOptimizationScenarios.CreateCandidate(101, "Stop 1", 60, 20_000m, 1.0m);
        var candidates = new[] { stop1 };
        var indexMap = new Dictionary<long, int> { [101L] = 1 };
        var minutes = new int[,]
        {
            { 0, 0, 0 },
            { 0, 0, 0 },
            { 0, 0, 0 },
        };
        var meters = new int[,]
        {
            { 0, 0, 0 },
            { 0, 0, 0 },
            { 0, 0, 0 },
        };
        var matrix = RouteDurationMatrix.Create(minutes, unreachable: null, meters: meters);
        var input = baseInput with
        {
            TransportMode = TransportMode.Walking,
            Candidates = candidates,
            MandatoryPoiIds = [101L],
            RestPreference = RestPreference.None,
        };

        var evaluated = _evaluator.Evaluate(input, [stop1], matrix, candidates, indexMap);

        evaluated.Should().NotBeNull();
        evaluated!.Plan.InitialLeg.Should().Be(new GeneratedBoundaryLeg(0, 0, TransportMode.Walking));
        evaluated.Plan.ReturnLeg.Should().Be(new GeneratedBoundaryLeg(0, 0, TransportMode.Walking));
    }

    [Fact]
    public void Evaluate_AfterALongLastVisit_GoesStraightBackWithoutARest()
    {
        var (baseInput, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var longStop = OptionalRouteOptimizationScenarios.CreateCandidate(101, "Long Stop", 130, 20_000m, 1.0m);
        var candidates = new[] { longStop };
        var indexMap = new Dictionary<long, int> { [101L] = 1 };
        var minutes = new int[,]
        {
            { 0, 7, 20 },
            { 8, 0, 15 },
            { 20, 16, 0 },
        };
        var meters = new int[,]
        {
            { 0, 2_300, 8_000 },
            { 2_400, 0, 5_100 },
            { 8_000, 5_200, 0 },
        };
        var matrix = RouteDurationMatrix.Create(minutes, unreachable: null, meters: meters);
        var input = baseInput with
        {
            AvailableMinutes = 300,
            TransportMode = TransportMode.Motorbike,
            Candidates = candidates,
            MandatoryPoiIds = [101L],
            RestPreference = RestPreference.Frequent,
        };

        var evaluated = _evaluator.Evaluate(input, [longStop], matrix, candidates, indexMap);

        evaluated.Should().NotBeNull();
        var lastItem = evaluated!.Plan.Items.Last();
        lastItem.Kind.Should().Be(ItineraryItemKind.Visit);
        lastItem.PointOfInterestId.Should().Be(101L);
        evaluated.Plan.InitialLeg.Should().Be(new GeneratedBoundaryLeg(7, 2_300, TransportMode.Motorbike));
        evaluated.Plan.ReturnLeg.Should().Be(new GeneratedBoundaryLeg(15, 5_100, TransportMode.Motorbike));
    }

    [Fact]
    public void BuildLegacyBaseline_PopulatesIdenticalInitialAndReturnBoundaryLegs()
    {
        var (baseInput, _) = OptionalRouteOptimizationScenarios.CreateZigzagScenario();
        var stop1 = OptionalRouteOptimizationScenarios.CreateCandidate(101, "Stop 1", 60, 20_000m, 1.0m);
        var stop2 = OptionalRouteOptimizationScenarios.CreateCandidate(102, "Stop 2", 60, 20_000m, 0.9m);
        var candidates = new[] { stop1, stop2 };
        var indexMap = new Dictionary<long, int> { [101L] = 1, [102L] = 2 };
        var minutes = new int[,]
        {
            { 0, 11, 22, 30 },
            { 12, 0, 6, 18 },
            { 21, 7, 0, 13 },
            { 29, 17, 14, 0 },
        };
        var meters = new int[,]
        {
            { 0, 3_600, 7_500, 10_000 },
            { 3_700, 0, 1_900, 6_200 },
            { 7_100, 2_100, 0, 4_400 },
            { 9_800, 6_000, 4_500, 0 },
        };
        var matrix = RouteDurationMatrix.Create(minutes, unreachable: null, meters: meters);
        var input = baseInput with
        {
            TransportMode = TransportMode.Car,
            Candidates = candidates,
            MandatoryPoiIds = [101L],
            RestPreference = RestPreference.None,
        };
        var optimizer = new OptionalRouteOptimizer(_evaluator);

        var baseline = optimizer.BuildLegacyBaseline(input, [stop1], matrix, candidates, indexMap, [stop2]);

        baseline.Should().NotBeNull();
        baseline!.Plan.InitialLeg.Should().Be(new GeneratedBoundaryLeg(11, 3_600, TransportMode.Car));
        baseline.Plan.ReturnLeg.Should().Be(new GeneratedBoundaryLeg(13, 4_400, TransportMode.Car));
        baseline.Plan.Items.Last().TravelDurationToNextMinutes.Should().BeNull();
    }
}