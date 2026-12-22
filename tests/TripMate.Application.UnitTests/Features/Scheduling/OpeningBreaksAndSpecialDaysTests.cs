using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Application.UnitTests.Features.Scheduling.Fixtures;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// UC-52 batch D (B4, B5): a lunch break splits the day and a special day replaces it, for the evaluator, the routing
/// windows and the planner alike.
/// </summary>
public sealed class OpeningBreaksAndSpecialDaysTests
{
    // Fixture start: Tuesday 2026-10-20 08:00 in Asia/Ho_Chi_Minh (01:00 UTC).
    private static readonly TimeZoneInfo Zone = OptionalRouteOptimizationScenarios.LocalTimeZone;
    private static readonly DateOnly Tuesday = new(2026, 10, 20);

    private static readonly GenerationOpeningHours[] DailyHalfSevenToFive =
        Enumerable.Range(0, 7)
            .Select(day => new GenerationOpeningHours((byte)day, new TimeOnly(7, 30), new TimeOnly(17, 0)))
            .ToArray();

    private static readonly GenerationOpeningBreak[] TuesdayLunch =
        [new GenerationOpeningBreak(2, new TimeOnly(11, 30), new TimeOnly(13, 30))];

    [Fact]
    public void Align_ArrivingBeforeABreakWithoutTimeToVisit_WaitsUntilItEnds()
    {
        var museum = Candidate(1, 60) with { OpeningBreaks = TuesdayLunch };

        ItineraryScheduleEvaluator.AlignToOpeningHours(Local(11, 0), museum, Zone)
            .Should().Be(Local(13, 30));
    }

    [Fact]
    public void Align_ArrivingBeforeABreakWithTimeToVisit_KeepsTheArrival()
    {
        var museum = Candidate(1, 30) with { OpeningBreaks = TuesdayLunch };

        ItineraryScheduleEvaluator.AlignToOpeningHours(Local(11, 0), museum, Zone).Should().Be(Local(11, 0));
    }

    [Fact]
    public void Fits_AVisitAcrossTheBreak_IsRejected()
    {
        var museum = Candidate(1, 75) with { OpeningBreaks = TuesdayLunch };

        ItineraryScheduleEvaluator.FitsOpeningHours(Local(10, 30), Local(11, 45), museum, Zone).Should().BeFalse();
        ItineraryScheduleEvaluator.FitsOpeningHours(Local(13, 30), Local(14, 45), museum, Zone).Should().BeTrue();
    }

    [Fact]
    public void Align_OnAClosedSpecialDay_WaitsForTheNextOpenDay()
    {
        var pagoda = Candidate(1, 60) with
        {
            OpeningExceptions = [new GenerationOpeningException(Tuesday, null, null)],
        };

        ItineraryScheduleEvaluator.AlignToOpeningHours(Local(9, 0), pagoda, Zone)
            .Should().Be(Local(7, 30).AddDays(1));
    }

    [Fact]
    public void SpecialHours_ReplaceTheWeekdayHoursAndBreak()
    {
        var pagoda = Candidate(1, 60) with
        {
            OpeningBreaks = TuesdayLunch,
            OpeningExceptions = [new GenerationOpeningException(Tuesday, new TimeOnly(12, 0), new TimeOnly(13, 0))],
        };

        ItineraryScheduleEvaluator.AlignToOpeningHours(Local(8, 0), pagoda, Zone).Should().Be(Local(12, 0));
        ItineraryScheduleEvaluator.FitsOpeningHours(Local(9, 0), Local(10, 0), pagoda, Zone).Should().BeFalse();
    }

    [Fact]
    public void Evaluate_DayPlan_NeverPlacesAVisitInsideTheBreak()
    {
        var first = Candidate(1, 180);
        var museum = Candidate(2, 60) with { OpeningBreaks = TuesdayLunch };
        var (input, matrix) = Plan(first, museum, availableMinutes: 12 * 60);
        var candidates = input.Candidates.ToArray();

        var evaluated = new ItineraryScheduleEvaluator().Evaluate(input, candidates, matrix, candidates, Indices(candidates));

        evaluated.Should().NotBeNull();
        var visit = evaluated!.Plan.Items.Single(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId == 2);
        visit.PlannedArrivalUtc.Should().Be(Local(13, 30));
        visit.PlannedDepartureUtc.Should().Be(Local(14, 30));
    }

    [Fact]
    public void Evaluate_DayPlan_RefusesAPlaceClosedOnThatSpecialDay()
    {
        var first = Candidate(1, 60);
        var closed = Candidate(2, 60) with
        {
            OpeningExceptions = [new GenerationOpeningException(Tuesday, null, null)],
        };
        var (input, matrix) = Plan(first, closed, availableMinutes: 10 * 60);
        var candidates = input.Candidates.ToArray();

        new ItineraryScheduleEvaluator().Evaluate(input, candidates, matrix, candidates, Indices(candidates))
            .Should().BeNull();
    }

    [Fact]
    public void RoutingStartAt_AgreesWithTheEvaluatorAroundABreak()
    {
        var first = Candidate(1, 180);
        var museum = Candidate(2, 60) with { OpeningBreaks = TuesdayLunch };
        var (input, matrix) = Plan(first, museum, availableMinutes: 12 * 60);
        var candidates = input.Candidates.ToArray();
        var context = RoutingContext.Create(
            input,
            matrix,
            candidates,
            Indices(candidates),
            new SchedulingGenerationOptions(),
            new MiniRoutingOptions(),
            reserveRestTime: false);
        var node = Enumerable.Range(0, context.Nodes.Count).Single(index => context.Nodes[index].Candidate.Id == 2);

        context.StartAt(node, Minutes(input, Local(11, 0))).Should().Be(Minutes(input, Local(13, 30)));
        context.StartAt(node, Minutes(input, Local(10, 0))).Should().Be(Minutes(input, Local(10, 0)));
        context.OpenWindows(node).Should().Equal(
            (Minutes(input, Local(7, 30)), Minutes(input, Local(11, 30))),
            (Minutes(input, Local(13, 30)), Minutes(input, Local(17, 0))));
    }

    [Fact]
    public void WithoutBreaksOrSpecialDays_OneWindowPerDayAsBefore()
    {
        var plain = Candidate(1, 60);
        var (input, matrix) = Plan(plain, Candidate(2, 60), availableMinutes: 10 * 60);
        var candidates = input.Candidates.ToArray();
        var context = RoutingContext.Create(
            input,
            matrix,
            candidates,
            Indices(candidates),
            new SchedulingGenerationOptions(),
            new MiniRoutingOptions(),
            reserveRestTime: false);
        var node = Enumerable.Range(0, context.Nodes.Count).Single(index => context.Nodes[index].Candidate.Id == 1);

        context.OpenWindows(node).Should().Equal((Minutes(input, Local(7, 30)), Minutes(input, Local(17, 0))));
    }

    private static (GenerationInput Input, RouteDurationMatrix Matrix) Plan(
        GenerationCandidate first,
        GenerationCandidate second,
        int availableMinutes)
    {
        var input = OptionalRouteOptimizationScenarios.CreateInput(
            availableMinutes,
            [first, second],
            mandatoryPoiIds: [first.Id, second.Id],
            budgetVnd: null);

        // Points: 0:Start, 1:first, 2:second, 3:End.
        var matrix = RouteDurationMatrix.Create(new int[,]
        {
            { 0, 10, 15, 5 },
            { 10, 0, 10, 10 },
            { 15, 10, 0, 10 },
            { 5, 10, 10, 0 },
        });
        return (input, matrix);
    }

    private static GenerationCandidate Candidate(long id, int visitMinutes) =>
        OptionalRouteOptimizationScenarios.CreateCandidate(
            id,
            $"Stop {id}",
            visitMinutes,
            cost: 0m,
            effectiveDesirabilityScore: 0.5m,
            openingHours: DailyHalfSevenToFive);

    private static Dictionary<long, int> Indices(IReadOnlyList<GenerationCandidate> candidates) =>
        candidates.Select((candidate, index) => (candidate.Id, Index: index + 1))
            .ToDictionary(pair => pair.Id, pair => pair.Index);

    private static int Minutes(GenerationInput input, DateTimeOffset at) => (int)(at - input.StartAtUtc).TotalMinutes;

    private static DateTimeOffset Local(int hour, int minute) =>
        new(2026, 10, 20, hour, minute, 0, TimeSpan.FromHours(7));
}