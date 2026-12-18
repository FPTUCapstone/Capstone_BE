using FluentAssertions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// UC-10 5.4: a day plan that crosses noon keeps a 45-minute lunch break. Every test starts at 08:00 in Vietnam on
/// Tuesday 2026-11-10 unless it says otherwise, with 5 minutes between any two points; the default buffers add 10
/// minutes before each visit and 15 before the end.
/// </summary>
public sealed class LunchBreakTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static readonly DateTimeOffset Morning = new(2026, 11, 10, 8, 0, 0, TimeSpan.FromHours(7));

    // ---- The policy ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("08:00", 330, true, true)]
    [InlineData("08:00", 329, true, false)]
    [InlineData("11:30", 120, true, true)]
    [InlineData("11:31", 300, true, false)]
    [InlineData("13:00", 300, true, false)]
    [InlineData("08:00", 600, false, false)]
    [InlineData("08:00", 600, true, true)]
    public void Applies_NeedsALunchBreakStartingByHalfPastElevenAndEndingFromHalfPastOne(
        string start, int minutes, bool lunchBreak, bool expected)
    {
        LunchBreakPolicy.Applies(Input(At(start), minutes, RestPreference.None, [], lunchBreak))
            .Should().Be(expected);
    }

    [Theory]
    [InlineData("13:01", "15:00", null)]
    [InlineData("13:00", "15:00", "13:00")]
    [InlineData("11:29", "12:59", null)]
    [InlineData("11:29", "13:00", null)]
    [InlineData("11:29", "13:01", "11:29")]
    [InlineData("11:29", null, null)]
    [InlineData("11:30", null, null)]
    [InlineData("12:00", null, null)]
    [InlineData("13:00", null, null)]
    [InlineData("11:45", "14:00", "11:45")]
    [InlineData("10:30", "14:00", "11:00")]
    [InlineData("10:29", "14:00", null)]
    [InlineData("09:00", "14:00", null)]
    public void StartAt_FollowsTheRules(string readyAt, string? nextDeparture, string? expected)
    {
        var input = Input(Morning, 540, RestPreference.None, []);

        var start = LunchBreakPolicy.StartAt(input, At(readyAt), nextDeparture is null ? null : At(nextDeparture));

        start.Should().Be(expected is null ? null : At(expected));
    }

    [Fact]
    public void StartAt_IsNullWhenLunchDoesNotApply_OrOnAnotherDay()
    {
        LunchBreakPolicy.StartAt(Input(Morning, 540, RestPreference.None, [], lunchBreak: false), At("11:15"), At("15:00"))
            .Should().BeNull();
        LunchBreakPolicy.StartAt(Input(Morning, 540, RestPreference.None, []), At("11:15").AddDays(1), At("15:00").AddDays(1))
            .Should().BeNull();
    }

    [Theory]
    [InlineData("10:00", 60, false)]
    [InlineData("10:30", 60, true)]
    [InlineData("13:30", 60, true)]
    [InlineData("14:00", 60, false)]
    public void IsLunchMeal_IsAFoodVisitThatTouchesElevenToTwo(string arrival, int minutes, bool expected)
    {
        LunchBreakPolicy.IsLunchMeal(Poi(1, "Restaurant", minutes, "Food & Drink"), At(arrival), Vietnam)
            .Should().Be(expected);
    }

    [Fact]
    public void IsLunchMeal_IsFalseForAMuseumAtNoon()
    {
        LunchBreakPolicy.IsLunchMeal(Poi(1, "Museum", 60), At("12:00"), Vietnam).Should().BeFalse();
    }

    // ---- The plan ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AddsLunchBetweenMorningAndAfternoonVisits()
    {
        var (input, matrix) = Scenario(RestPreference.Auto, [Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180)]);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        var lunch = plan.Items.Should().ContainSingle(item => item.RecommendationReason == RestStopReasons.LunchCode).Subject;
        lunch.Kind.Should().Be(ItineraryItemKind.Rest);
        lunch.PointOfInterestId.Should().BeNull();
        lunch.IsMandatory.Should().BeFalse();
        (lunch.PlannedDepartureUtc - lunch.PlannedArrivalUtc).Should().Be(TimeSpan.FromMinutes(LunchBreakPolicy.DurationMinutes));
        Local(lunch.PlannedArrivalUtc).Should().BeGreaterThanOrEqualTo(TimeSpan.FromHours(11)).And.BeLessThanOrEqualTo(TimeSpan.FromHours(13));
        Timeline(plan).Should().Equal(
            "Visit 1 08:15-11:15",
            "Rest Lunch break 11:15-12:00",
            "Visit 2 12:15-15:15");
    }

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task GenerateAsync_AddsLunch_AndThePlanPassesTheValidator(SchedulingSolverMode mode)
    {
        var (input, matrix) = Scenario(RestPreference.Auto, [Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180)]);

        var result = await new ItineraryGenerationService(
                new FixedRouting(matrix), new SchedulingGenerationOptions { SolverMode = mode })
            .GenerateAsync(input, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Timeline(result.Value).Should().Equal(
            "Visit 1 08:15-11:15",
            "Rest Lunch break 11:15-12:00",
            "Visit 2 12:15-15:15");
    }

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task GenerateAsync_WithoutOptimization_AlsoAddsLunch(SchedulingSolverMode mode)
    {
        var (input, matrix) = Scenario(RestPreference.Auto, [Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180)]);

        var result = await new ItineraryGenerationService(
                new FixedRouting(matrix),
                new SchedulingGenerationOptions { SolverMode = mode, EnableOptionalRouteOptimization = false })
            .GenerateAsync(input, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Count(item => item.RecommendationReason == RestStopReasons.LunchCode).Should().Be(1);
    }

    [Fact]
    public async Task ChosenLunchMeal_ReplacesTheBreak()
    {
        // The restaurant is visited 11:00-12:30, so nothing is left to add after it although the next visit is late.
        var (input, matrix) = Scenario(RestPreference.Auto,
            [Poi(1, "Museum 1", 150), Poi(2, "Restaurant", 90, "Food & Drink", sheltered: true), Poi(3, "Museum 3", 90)]);

        var plan = (await Fixed(input, matrix, 1, 2, 3)).Value;

        Timeline(plan).Should().Equal("Visit 1 08:15-10:45", "Visit 2 11:00-12:30", "Visit 3 12:45-14:15");
    }

    [Fact]
    public async Task ChosenLunchMeal_ComingNext_DefersTheBreakToTheMeal()
    {
        // After the long morning visit it is 11:45 and the next stop is the restaurant: no break before a meal.
        var (input, matrix) = Scenario(RestPreference.None,
            [Poi(1, "Museum 1", 210), Poi(2, "Restaurant", 60, "Food & Drink"), Poi(3, "Museum 3", 90)]);

        var plan = (await Fixed(input, matrix, 1, 2, 3)).Value;

        Timeline(plan).Should().Equal("Visit 1 08:15-11:45", "Visit 2 12:00-13:00", "Visit 3 13:15-14:45");
    }

    [Fact]
    public async Task AfternoonTrip_HasNoLunch()
    {
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 120), Poi(2, "Museum 2", 120)],
            start: At("13:00"), minutes: 480);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        plan.Items.Should().OnlyContain(item => item.Kind == ItineraryItemKind.Visit);
    }

    [Fact]
    public async Task LongVisitAcrossNoon_HasNoLunch()
    {
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 330)]);

        var plan = (await Fixed(input, matrix, 1)).Value;

        Timeline(plan).Should().Equal("Visit 1 08:15-13:45");
    }

    [Fact]
    public async Task VisitThatNeedsMoreThanHalfAnHourOfWaitingToReachEleven_GetsNoLunchBefore()
    {
        // The first visit ends at 10:00: lunch would start at 11:00, an hour later, so the long visit that follows counts as the meal.
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 105), Poi(2, "Museum 2", 240)]);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        Timeline(plan).Should().Equal("Visit 1 08:15-10:00", "Visit 2 10:15-14:15");
    }

    [Fact]
    public async Task WaitingExactlyHalfAnHourForEleven_StillGetsLunchAtEleven()
    {
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 135), Poi(2, "Museum 2", 240)]);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        Timeline(plan).Should().Equal(
            "Visit 1 08:15-10:30",
            "Rest Lunch break 11:00-11:45",
            "Visit 2 12:00-16:00");
    }

    [Fact]
    public async Task LunchCountsAsRest_AutoRestIsNotAddedOnTop()
    {
        var (input, matrix) = Scenario(RestPreference.Auto, [Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180)]);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        plan.Items.Count(item => item.Kind == ItineraryItemKind.Rest).Should().Be(1);
    }

    [Fact]
    public async Task LunchWithoutRestPreference_IsTheOnlyRest()
    {
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180)]);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        plan.Items.Where(item => item.Kind == ItineraryItemKind.Rest).Select(item => item.RecommendationReason)
            .Should().Equal(RestStopReasons.LunchCode);
    }

    [Fact]
    public async Task LunchWithFrequentRest_DoesNotRestAfterTheLastVisit()
    {
        var (input, matrix) = Scenario(RestPreference.Frequent, [Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180)]);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        Timeline(plan).Should().Equal(
            "Visit 1 08:15-11:15",
            "Rest Lunch break 11:15-12:00",
            "Visit 2 12:15-15:15");
    }

    [Fact]
    public async Task Off_KeepsTheOldPlan()
    {
        var pois = new[] { Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180) };
        var (off, matrix) = Scenario(RestPreference.Auto, pois, lunchBreak: false);

        var plan = (await Fixed(off, matrix, 1, 2)).Value;

        Timeline(plan).Should().Equal(
            "Visit 1 08:15-11:15",
            "Rest Free/rest time 11:15-11:45",
            "Visit 2 12:00-15:00");
        plan.EndAtUtc.Should().Be(At("15:20"));
    }

    [Fact]
    public async Task LunchPushingPastTheWindow_IsInfeasible()
    {
        // The lunch sits between the two visits (ready 11:15, the second would end 15:15): without it the plan ends
        // 14:50 inside the 420-minute window (15:00), with it the second visit is pushed past the window.
        var pois = new[] { Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180) };
        var (withLunch, matrix) = Scenario(RestPreference.None, pois, minutes: 420);
        var (withoutLunch, _) = Scenario(RestPreference.None, pois, minutes: 420, lunchBreak: false);

        (await Fixed(withoutLunch, matrix, 1, 2)).IsSuccess.Should().BeTrue();
        (await Fixed(withLunch, matrix, 1, 2)).IsFailure.Should().BeTrue();
        var generated = await new ItineraryGenerationService(new FixedRouting(matrix)).GenerateAsync(withLunch, CancellationToken.None);
        generated.IsFailure.Should().BeTrue();
        generated.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
    }

    [Theory]
    [InlineData(329, 0)]
    [InlineData(330, 1)]
    public async Task WindowEndingBeforeHalfPastOne_HasNoLunch_AndTheExactEndFitsWithLunch(int minutes, int lunches)
    {
        // The long visit ends 11:45 and the short one follows: with lunch the plan is back at 13:30 exactly.
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 210), Poi(2, "Museum 2", 25)], minutes: minutes);

        var result = await Fixed(input, matrix, 1, 2);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Count(item => item.RecommendationReason == RestStopReasons.LunchCode).Should().Be(lunches);
    }

    [Fact]
    public async Task StartAfterHalfPastEleven_HasNoLunch()
    {
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 90), Poi(2, "Museum 2", 90)],
            start: At("11:45"), minutes: 300);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        plan.Items.Should().OnlyContain(item => item.Kind == ItineraryItemKind.Visit);
    }

    [Fact]
    public async Task OpeningWaitThatAlreadyCoversNoon_HasNoLunch()
    {
        // The second place opens at 12:30: the first visit ends 09:15, lunch would start two hours later.
        var late = Poi(2, "Museum 2", 90, opens: new TimeOnly(12, 30));
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 60), late]);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        Timeline(plan).Should().Equal("Visit 1 08:15-09:15", "Visit 2 12:30-14:00");
    }

    [Fact]
    public async Task OpeningWaitStartingNearEleven_StillGetsLunchBeforeIt()
    {
        var late = Poi(2, "Museum 2", 90, opens: new TimeOnly(12, 30));
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 150), late]);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        Timeline(plan).Should().Equal(
            "Visit 1 08:15-10:45",
            "Rest Lunch break 11:00-11:45",
            "Visit 2 12:30-14:00");
    }

    /// <summary>R12: lunch is only ever between visits; the day is over after the last one.</summary>
    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task LastVisitEndingInTheLunchWindow_GetsNoTrailingLunch_AndTheSamePlanAsWithLunchOff(SchedulingSolverMode mode)
    {
        // 08:00 to 13:30, the only visit ends 13:00 and the traveler is back at 13:20: a trailing lunch would not fit.
        var pois = new[] { Poi(1, "Museum 1", 285) };
        var (on, matrix) = Scenario(RestPreference.None, pois, minutes: 330);
        var (off, _) = Scenario(RestPreference.None, pois, minutes: 330, lunchBreak: false);
        var routing = new FixedRouting(matrix);
        var options = new SchedulingGenerationOptions { SolverMode = mode };

        var withLunch = await new ItineraryGenerationService(routing, options).GenerateAsync(on, CancellationToken.None);
        var withoutLunch = await new ItineraryGenerationService(routing, options).GenerateAsync(off, CancellationToken.None);

        withLunch.IsSuccess.Should().BeTrue(withLunch.ErrorMessage);
        Timeline(withLunch.Value).Should().Equal("Visit 1 08:15-13:00");
        withLunch.Value.Items.Should().Equal(withoutLunch.Value.Items);
        withLunch.Value.EndAtUtc.Should().Be(withoutLunch.Value.EndAtUtc);
    }

    [Fact]
    public async Task LastVisitEndingAtNoon_GetsNoTrailingLunch()
    {
        var (input, matrix) = Scenario(RestPreference.None, [Poi(1, "Museum 1", 220)], minutes: 420);

        var plan = (await Fixed(input, matrix, 1)).Value;

        Timeline(plan).Should().Equal("Visit 1 08:15-11:55");
    }

    [Fact]
    public async Task LunchBetweenVisits_IsExactlyOneBreak_InALongerDay()
    {
        var (input, matrix) = Scenario(RestPreference.None,
            [Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 60), Poi(3, "Museum 3", 60)], minutes: 600);

        var plan = (await Fixed(input, matrix, 1, 2, 3)).Value;

        Timeline(plan).Should().Equal(
            "Visit 1 08:15-11:15",
            "Visit 2 11:30-12:30",
            "Rest Lunch break 12:30-13:15",
            "Visit 3 13:30-14:30");
    }

    /// <summary>
    /// Every solver finds plans with optional places and a rest place in the pool, and every plan passes the validator
    /// (generation throws if it does not), whatever the visit lengths, the start and the rest preference.
    /// </summary>
    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic, true)]
    [InlineData(SchedulingSolverMode.Heuristic, false)]
    [InlineData(SchedulingSolverMode.Csp, true)]
    public async Task EverySolverPlan_WithOptionalPlacesAndARestPlace_PassesTheValidator(SchedulingSolverMode mode, bool optimize)
    {
        var options = new SchedulingGenerationOptions { SolverMode = mode, EnableOptionalRouteOptimization = optimize };
        var lunches = 0;
        foreach (var start in new[] { "07:00", "08:00", "09:30", "10:45", "11:30" })
            foreach (var rest in new[] { RestPreference.None, RestPreference.Auto, RestPreference.Frequent })
                foreach (var chosen in new[] { 45, 100, 150, 210 })
                {
                    var pois = new[]
                    {
                        Poi(1, "Chosen", chosen),
                        Poi(2, "Optional 1", 90),
                        Poi(3, "Optional 2", 120),
                        Poi(4, "Cafe", 30, "Cafe"),
                    };
                    var (input, matrix) = Scenario(rest, pois, start: At(start), minutes: 480);
                    input = input with { MandatoryPoiIds = [1] };

                    var result = await new ItineraryGenerationService(new FixedRouting(matrix), options)
                        .GenerateAsync(input, CancellationToken.None);

                    result.IsSuccess.Should().BeTrue($"{mode}/{optimize} {start} {rest} {chosen}: {result.ErrorMessage}");
                    lunches += result.Value.Items.Count(item => item.RecommendationReason == RestStopReasons.LunchCode);
                }

        if (mode == SchedulingSolverMode.Heuristic)
        {
            // The Csp may choose plans with no visit after the lunch hour; the heuristic's sweep must contain some.
            lunches.Should().BeGreaterThan(0);
        }
    }

    /// <summary>
    /// QA 2026-12-18: the free rest pushed the next visit past 13:00, so the day had no lunch at all. The lunch break now
    /// takes the place of that rest, also when it has to wait for 11:00 as long as the rest would have lasted.
    /// </summary>
    [Theory]
    [InlineData(150, "Visit 1 08:15-10:45", "Rest Lunch break 11:00-11:45", "Visit 2 12:00-14:00")]
    [InlineData(130, "Visit 1 08:15-10:25", "Rest Lunch break 11:00-11:45", "Visit 2 12:00-14:00")]
    public async Task RestThatWouldLoseTheLunch_IsReplacedByIt(int firstVisit, params string[] expected)
    {
        var (input, matrix) = Scenario(
            firstVisit == 130 ? RestPreference.Frequent : RestPreference.Auto,
            [Poi(1, "Museum 1", firstVisit), Poi(2, "Museum 2", 120)]);

        var plan = (await Fixed(input, matrix, 1, 2)).Value;

        Timeline(plan).Should().Equal(expected);
    }

    [Fact]
    public async Task RestThatLeavesTimeForLunchLater_IsKept()
    {
        var (input, matrix) = Scenario(RestPreference.Auto, [Poi(1, "Museum 1", 150), Poi(2, "Museum 2", 60), Poi(3, "Museum 3", 60)]);

        var plan = (await Fixed(input, matrix, 1, 2, 3)).Value;

        Timeline(plan).Should().Equal(
            "Visit 1 08:15-10:45",
            "Rest Free/rest time 10:45-11:15",
            "Visit 2 11:30-12:30",
            "Rest Lunch break 12:30-13:15",
            "Visit 3 13:30-14:30");
    }

    [Fact]
    public async Task EditingTheSameStops_GivesTheSamePlan()
    {
        var (input, matrix) = Scenario(RestPreference.Auto, [Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180)]);

        var first = (await Fixed(input, matrix, 1, 2)).Value;
        var again = (await Fixed(input, matrix, 1, 2)).Value;

        again.Items.Should().Equal(first.Items);
    }

    // ---- The validator -------------------------------------------------------------------------------------------

    [Fact]
    public void Validator_AcceptsTheEvaluatorsPlan()
    {
        var (input, matrix, candidates, plan) = EvaluatedPlan();

        var act = () => new GeneratedItineraryInvariantValidator().Validate(input, matrix, candidates, plan);

        act.Should().NotThrow();
    }

    [Fact]
    public void Validator_RejectsAPlanWithoutTheLunchItem()
    {
        var (input, matrix, candidates, plan) = EvaluatedPlan();
        var items = plan.Items.Where(item => item.RecommendationReason != RestStopReasons.LunchCode).ToArray();
        var withoutLunch = plan with
        {
            Items = items.Select((item, index) => item with { SequenceNo = index + 1 }).ToArray(),
        };

        var act = () => new GeneratedItineraryInvariantValidator().Validate(input, matrix, candidates, withoutLunch);

        act.Should().Throw<InvalidOperationException>().WithMessage("*lunch*");
    }

    [Fact]
    public void Validator_RejectsALunchItemAtTheWrongTime()
    {
        var (input, matrix, candidates, plan) = EvaluatedPlan();
        var late = plan with
        {
            Items = plan.Items.Select(item => item.RecommendationReason == RestStopReasons.LunchCode
                ? item with
                {
                    PlannedArrivalUtc = item.PlannedArrivalUtc.AddMinutes(5),
                    PlannedDepartureUtc = item.PlannedDepartureUtc.AddMinutes(5),
                }
                : item).ToArray(),
        };

        var act = () => new GeneratedItineraryInvariantValidator().Validate(input, matrix, candidates, late);

        act.Should().Throw<InvalidOperationException>().WithMessage("*lunch*");
    }

    [Fact]
    public void Validator_RejectsALunchItemWhenTheTravelerTurnedItOff()
    {
        var (input, matrix, candidates, plan) = EvaluatedPlan();

        var act = () => new GeneratedItineraryInvariantValidator()
            .Validate(input with { LunchBreak = false }, matrix, candidates, plan);

        act.Should().Throw<InvalidOperationException>().WithMessage("*lunch*");
    }

    [Fact]
    public void Validator_RejectsASecondLunchItem()
    {
        var (input, matrix, candidates, plan) = EvaluatedPlan();
        var lunch = plan.Items.Single(item => item.RecommendationReason == RestStopReasons.LunchCode);
        var visit2 = plan.Items.Last();
        var items = new[]
        {
            plan.Items.First(),
            lunch,
            lunch with { SequenceNo = 3, PlannedArrivalUtc = lunch.PlannedDepartureUtc, PlannedDepartureUtc = lunch.PlannedDepartureUtc.AddMinutes(45) },
            visit2 with { SequenceNo = 4 },
        };

        var act = () => new GeneratedItineraryInvariantValidator().Validate(input, matrix, candidates, plan with { Items = items });

        act.Should().Throw<InvalidOperationException>().WithMessage("*lunch*");
    }

    [Fact]
    public void Validator_RejectsATrailingLunchItem_AndDoesNotDemandOne()
    {
        var candidates = new[] { Poi(1, "Museum 1", 220) };
        var (input, matrix) = Scenario(RestPreference.None, candidates, minutes: 420);
        var indices = new Dictionary<long, int> { [1] = 1 };
        var plan = new ItineraryScheduleEvaluator().Evaluate(input, candidates, matrix, candidates, indices)!.Plan;
        var visit = plan.Items.Single();
        var trailing = plan with
        {
            Items =
            [
                visit,
                new GeneratedItineraryItem(
                    2, null, null, ItineraryItemKind.Rest, visit.PlannedDepartureUtc,
                    visit.PlannedDepartureUtc.AddMinutes(45), false, null, RestStopReasons.LunchCode),
            ],
            EndAtUtc = plan.EndAtUtc.AddMinutes(45),
            TotalDurationMinutes = plan.TotalDurationMinutes + 45,
        };

        var validator = new GeneratedItineraryInvariantValidator();
        var reject = () => validator.Validate(input, matrix, candidates, trailing);
        var accept = () => validator.Validate(input, matrix, candidates, plan);

        reject.Should().Throw<InvalidOperationException>().WithMessage("*lunch*");
        accept.Should().NotThrow();
    }

    [Fact]
    public void Validator_RejectsALunchItemThatNamesAPlace()
    {
        var (input, matrix, candidates, plan) = EvaluatedPlan();
        var named = plan with
        {
            Items = plan.Items.Select(item => item.RecommendationReason == RestStopReasons.LunchCode
                ? item with { PointOfInterestId = 1, PointOfInterestName = "Museum 1" }
                : item).ToArray(),
        };

        var act = () => new GeneratedItineraryInvariantValidator().Validate(input, matrix, candidates, named);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ForTraveler_TranslatesTheLunchCode()
    {
        RestStopReasons.ForTraveler(ItineraryItemKind.Rest, RestStopReasons.LunchCode).Should().Be("Nghỉ ăn trưa");
        RestStopReasons.ForTraveler(ItineraryItemKind.Rest, RestStopReasons.FreeTimeCode).Should().Be(RestStopReasons.FreeTime);
    }

    // ---- Helpers -------------------------------------------------------------------------------------------------

    private static (GenerationInput Input, RouteDurationMatrix Matrix, IReadOnlyList<GenerationCandidate> Candidates, GeneratedItineraryPlan Plan)
        EvaluatedPlan()
    {
        var candidates = new[] { Poi(1, "Museum 1", 180), Poi(2, "Museum 2", 180) };
        var (input, matrix) = Scenario(RestPreference.Auto, candidates);
        var indices = new Dictionary<long, int> { [1] = 1, [2] = 2 };
        var schedule = new ItineraryScheduleEvaluator().Evaluate(input, candidates, matrix, candidates, indices);
        schedule.Should().NotBeNull();
        return (input, matrix, candidates, schedule!.Plan);
    }

    private static DateTimeOffset At(string time) =>
        new(2026, 11, 10, int.Parse(time[..2]), int.Parse(time[3..]), 0, TimeSpan.FromHours(7));

    private static TimeSpan Local(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Vietnam).TimeOfDay;

    private static string[] Timeline(GeneratedItineraryPlan plan) =>
        plan.Items.OrderBy(item => item.SequenceNo).Select(item =>
        {
            var span = $"{Local(item.PlannedArrivalUtc):hh\\:mm}-{Local(item.PlannedDepartureUtc):hh\\:mm}";
            return item.Kind == ItineraryItemKind.Visit
                ? $"Visit {item.PointOfInterestId} {span}"
                : $"Rest {item.RecommendationReason} {span}";
        }).ToArray();

    private static GenerationInput Input(
        DateTimeOffset start,
        int minutes,
        RestPreference rest,
        IReadOnlyList<GenerationCandidate> pois,
        bool lunchBreak = true) =>
        new(start, Vietnam, new RoutePoint(16m, 108m), new RoutePoint(16m, 108m), minutes, TransportMode.Motorbike, rest,
            null, pois, pois.Select(poi => poi.Id).ToArray(), LunchBreak: lunchBreak);

    private static (GenerationInput Input, RouteDurationMatrix Matrix) Scenario(
        RestPreference rest,
        IReadOnlyList<GenerationCandidate> pois,
        DateTimeOffset? start = null,
        int minutes = 540,
        bool lunchBreak = true)
    {
        var size = pois.Count + 2;
        var legs = new int[size, size];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                legs[row, column] = row == column ? 0 : 5;
            }
        }

        return (Input(start ?? Morning, minutes, rest, pois, lunchBreak), RouteDurationMatrix.Create(legs));
    }

    private static GenerationCandidate Poi(
        long id,
        string name,
        int minutes,
        string category = "Museum",
        bool sheltered = false,
        TimeOnly? opens = null) =>
        new(id, name, new RoutePoint(16m, 108m), minutes, 50_000m,
            Enumerable.Range(0, 7)
                .Select(day => new GenerationOpeningHours((byte)day, opens ?? new TimeOnly(0, 0), new TimeOnly(23, 59)))
                .ToArray(),
            CategoryName: category, HasShelter: sheltered);

    private static Task<Result<GeneratedItineraryPlan>> Fixed(GenerationInput input, RouteDurationMatrix matrix, params long[] order) =>
        new ItineraryGenerationService(new FixedRouting(matrix))
            .GenerateFixedOrderAsync(input, order, CancellationToken.None);

    private sealed class FixedRouting(RouteDurationMatrix matrix) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode mode, CancellationToken token) => Task.FromResult(matrix);
    }
}