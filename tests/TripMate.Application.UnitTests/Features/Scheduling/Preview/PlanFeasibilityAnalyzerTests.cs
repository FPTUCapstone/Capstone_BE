using System.Diagnostics;

using FluentAssertions;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Preview;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Preview;

/// <summary>
/// Trips start on Tuesday 2026-11-10 at 08:00 in Vietnam. With the default buffers a leg costs 10 minutes more than
/// the road, and the last one 15. A window of 300 minutes or more gets one 30-minute automatic rest.
/// </summary>
public sealed class PlanFeasibilityAnalyzerTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private static readonly DateTimeOffset DayBefore = Local(8, 0).AddDays(-1);

    [Fact]
    public async Task Fits_IsFeasibleWithoutOptions()
    {
        var result = await Analyze(Trip(480, Poi(1, 60), Poi(2, 60)), new Roads(5));

        result.Feasible.Should().BeTrue();
        result.RequiredMinutes.Should().BeNull();
        result.Options.Should().BeEmpty();
        result.BlockedPlaces.Should().BeEmpty();
    }

    [Fact]
    public async Task NoChosenPlaces_IsFeasible()
    {
        var roads = new Roads(5);

        var result = await Analyze(Trip(480), roads);

        result.Feasible.Should().BeTrue();
        roads.Requests.Should().BeEmpty();
    }

    /// <summary>
    /// 90 minutes between places, 5 from the start and back: 15 + 120 + 30 (rest) + 100 + 120 + 100 + 120 + 20 = 625
    /// for three places and 405 for two.
    /// </summary>
    [Fact]
    public async Task ThreeFarPlaces_OfferEndLaterAndDrop()
    {
        var input = Trip(480, Poi(1, 120), Poi(2, 120), Poi(3, 120));
        var roads = FarApart();

        var result = await Analyze(input, roads);

        result.Feasible.Should().BeFalse();
        result.RequiredMinutes.Should().Be(630);
        result.BlockedPlaces.Should().BeEmpty();
        result.Options.Select(option => option.Kind).Distinct().Should().Equal(
            PlanOptionKind.EndLater, PlanOptionKind.StartEarlier, PlanOptionKind.DropPlaces);

        var endLater = result.Options.Single(option => option.Kind == PlanOptionKind.EndLater);
        endLater.StartAtUtc.Should().Be(Local(8, 0));
        endLater.AvailableMinutes.Should().Be(630);
        endLater.EndAtUtc.Should().Be(Local(18, 25));
        endLater.MandatoryPoiIds.Should().Equal(1, 2, 3);
        endLater.AllowShorterVisits.Should().BeFalse();

        // The old return time is 16:00; 05:30 is the first half-hour step whose window holds 625 minutes.
        var startEarlier = result.Options.Single(option => option.Kind == PlanOptionKind.StartEarlier);
        startEarlier.StartAtUtc.Should().Be(Local(5, 30));
        startEarlier.AvailableMinutes.Should().Be(630);

        var drops = result.Options.Where(option => option.Kind == PlanOptionKind.DropPlaces).ToArray();
        drops.Should().HaveCount(3);
        drops.Should().OnlyContain(option => option.DroppedPoiIds.Count == 1
            && option.MandatoryPoiIds.Count == 2
            && !option.MandatoryPoiIds.Contains(option.DroppedPoiIds[0])
            && option.StartAtUtc == Local(8, 0)
            && option.AvailableMinutes == 480);

        // One matrix for every trial, with the points the generation service asks for.
        roads.Requests.Should().ContainSingle().Which.Should().Equal(
            [input.Start, .. input.Candidates.Select(candidate => candidate.Location), input.End]);
        await AssertEveryOfferCanBeCreated(input, result, FarApart(), DayBefore);
    }

    /// <summary>
    /// Lunch changes with the window, so the trial runs must carry what they were run with. At 300 minutes the window
    /// ends 13:00 and lunch does not apply; with lunch between the two visits the places need until 14:50, so the offered
    /// window applies it.
    /// </summary>
    [Fact]
    public async Task EndLaterOffer_WhereLunchAppliesOnlyInTheOfferedWindow_IsRunWithLunch()
    {
        var input = Trip(300, Poi(1, 150), Poi(2, 150)) with { LunchBreak = true };
        LunchBreakPolicy.Applies(input).Should().BeFalse();

        var result = await Analyze(input, new Roads(5));

        result.Feasible.Should().BeFalse();
        var endLater = result.Options.Single(option => option.Kind == PlanOptionKind.EndLater);
        endLater.AvailableMinutes.Should().Be(420);
        LunchBreakPolicy.Applies(input with { AvailableMinutes = endLater.AvailableMinutes }).Should().BeTrue();
        endLater.EndAtUtc.Should().Be(Local(14, 50));
        var plan = await ItineraryGenerationService.ForTrialRuns(new Roads(5), new SchedulingGenerationOptions())
            .GenerateAsync(input with { AvailableMinutes = endLater.AvailableMinutes }, CancellationToken.None);
        plan.Value.Items.Should().ContainSingle(item => item.RecommendationReason == RestStopReasons.LunchCode);
        await AssertEveryOfferCanBeCreated(input, result, new Roads(5), DayBefore);
    }

    /// <summary>Starting before 11:30 is what makes lunch apply to the offer; the original start (11:45) has none.</summary>
    [Fact]
    public async Task StartEarlierOffer_ThatCrossesIntoLunchTime_IsRunWithLunch()
    {
        var input = Trip(200, Poi(1, 60), Poi(2, 100)) with { StartAtUtc = Local(11, 45), LunchBreak = true };
        LunchBreakPolicy.Applies(input).Should().BeFalse();

        var result = await Analyze(input, new Roads(5));

        result.Feasible.Should().BeFalse();
        var earlier = result.Options.Single(option => option.Kind == PlanOptionKind.StartEarlier);
        earlier.StartAtUtc.Should().Be(Local(11, 15));
        earlier.AvailableMinutes.Should().Be(230);
        LunchBreakPolicy.Applies(input with { StartAtUtc = earlier.StartAtUtc, AvailableMinutes = earlier.AvailableMinutes })
            .Should().BeTrue();
        await AssertEveryOfferCanBeCreated(input, result, new Roads(5), DayBefore);
    }

    [Fact]
    public async Task SmallOverflow_ShorterVisitsComesFirst()
    {
        // 15 + 120 + 15 + 120 + 20 = 290, so 20 minutes are missing.
        var input = Trip(270, Poi(1, 120), Poi(2, 120));

        var result = await Analyze(input, new Roads(5));

        var shorter = result.Options[0];
        shorter.Kind.Should().Be(PlanOptionKind.ShorterVisits);
        shorter.AllowShorterVisits.Should().BeTrue();
        shorter.StartAtUtc.Should().Be(input.StartAtUtc);
        shorter.AvailableMinutes.Should().Be(270);
        shorter.MandatoryPoiIds.Should().Equal(1, 2);
        shorter.ShortenedVisits.Should().NotBeEmpty();
        shorter.ShortenedVisits.Should().OnlyContain(visit => visit.FromMinutes == 120 && visit.ToMinutes >= 90);
        shorter.ShortenedVisits.Sum(visit => visit.FromMinutes - visit.ToMinutes).Should().Be(20);
        await AssertEveryOfferCanBeCreated(input, result, new Roads(5), DayBefore);
    }

    [Fact]
    public async Task ClosedThatDay_IsBlocked_AndOffersNoTimeShift()
    {
        var closedOnTuesday = Poi(2, 60) with { OpeningHours = [Hours(3, 0, 23)] };
        var input = Trip(480, Poi(1, 60), closedOnTuesday);

        var result = await Analyze(input, new Roads(5));

        result.Feasible.Should().BeFalse();
        result.RequiredMinutes.Should().BeNull();
        var blocked = result.BlockedPlaces.Should().ContainSingle().Subject;
        blocked.Should().BeEquivalentTo(new
        {
            PoiId = 2L,
            PoiName = "Museum 2",
            Reason = StopInfeasibilityReasons.ClosedThatDay,
            ClosesAt = (TimeOnly?)null,
        });
        // UC-10 D5: the traveler learns when it opens (3 = Wednesday).
        blocked.OpenDays.Should().Equal(3);
        var drop = result.Options.Should().ContainSingle().Subject;
        drop.Kind.Should().Be(PlanOptionKind.DropPlaces);
        drop.DroppedPoiIds.Should().Equal(2);
    }

    [Fact]
    public async Task OtherBlockReasons_ListNoOpenDays()
    {
        var input = Trip(480, Poi(1, 60), Poi(2, 60));
        var island = input.Candidates.Last().Location;
        var roads = new Roads((from, to) => from != to && (from == island || to == island) ? null : 5);

        var result = await Analyze(input, roads);

        result.BlockedPlaces.Should().ContainSingle().Which.OpenDays.Should().BeNull();
    }

    /// <summary>
    /// UC-10 D5 (2026-12-22): a 08:00 start with three hours does not fit a two-hour visit that opens at 10:00. Starting at
    /// 09:30 with the same three hours does (10:00-12:00, back 12:20).
    /// </summary>
    [Fact]
    public async Task OpensLaterThanTheStart_OffersStartLater()
    {
        var opensAtTen = Poi(1, 120) with { OpeningHours = [Hours(2, 10, 23)] };
        var input = Trip(180, opensAtTen);

        var result = await Analyze(input, new Roads(5));

        var later = result.Options.Should().ContainSingle(option => option.Kind == PlanOptionKind.StartLater).Subject;
        later.StartAtUtc.Should().Be(Local(9, 30));
        later.AvailableMinutes.Should().Be(180);
        later.MandatoryPoiIds.Should().Equal(1);
        await AssertEveryOfferCanBeCreated(input, result, new Roads(5), DayBefore);
    }

    [Fact]
    public async Task PlacesOpenAtTheStart_OfferNoStartLater()
    {
        var input = Trip(480, Poi(1, 120), Poi(2, 120), Poi(3, 120));

        var result = await Analyze(input, FarApart());

        result.Options.Should().NotContain(option => option.Kind == PlanOptionKind.StartLater);
    }

    [Fact]
    public async Task StartLater_NeverEndsAfterTheDay()
    {
        // Opens at 22:00; a two-hour visit cannot end before 23:59 in any window of three hours.
        var opensAtTen = Poi(1, 120) with { OpeningHours = [Hours(2, 22, 23)] };
        var input = Trip(180, opensAtTen) with { StartAtUtc = Local(19, 0) };

        var result = await Analyze(input, new Roads(5));

        result.Options.Should().NotContain(option => option.Kind == PlanOptionKind.StartLater);
    }

    /// <summary>
    /// Arriving at 08:15 a 120-minute visit misses the 09:50 closing time. No later return helps; a shorter visit or an
    /// earlier start does.
    /// </summary>
    [Fact]
    public async Task ClosesBeforeTheVisitEnds_IsNamedWithItsClosingTime()
    {
        var closesEarly = Poi(1, 120) with
        {
            OpeningHours = [new GenerationOpeningHours(2, new TimeOnly(0, 0), new TimeOnly(9, 50))],
        };
        var input = Trip(480, closesEarly);

        var result = await Analyze(input, new Roads(5));

        result.BlockedPlaces.Should().Equal(
            new BlockedPlace(1, "Museum 1", StopInfeasibilityReasons.ClosedAtArrival, new TimeOnly(9, 50)));
        result.Options.Select(option => option.Kind).Should().Equal(
            PlanOptionKind.ShorterVisits, PlanOptionKind.StartEarlier);
        result.Options[1].StartAtUtc.Should().Be(Local(7, 30));
        result.Options[1].AvailableMinutes.Should().Be(510);
        await AssertEveryOfferCanBeCreated(input, result, new Roads(5), DayBefore);
    }

    [Fact]
    public async Task Unreachable_IsBlocked_AndOffersNoTimeShift()
    {
        var input = Trip(480, Poi(1, 60), Poi(2, 60));
        var island = input.Candidates.Last().Location;
        var roads = new Roads((from, to) => from != to && (from == island || to == island) ? null : 5);

        var result = await Analyze(input, roads);

        result.BlockedPlaces.Should().Equal(new BlockedPlace(2, "Museum 2", StopInfeasibilityReasons.Unreachable, null));
        result.Options.Should().ContainSingle().Which.DroppedPoiIds.Should().Equal(2);
        roads.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(7, 40, null)]
    [InlineData(5, 45, null)]
    [InlineData(5, 30, null)]
    [InlineData(5, 16, null)]
    [InlineData(5, 15, 330)]
    public async Task TripToday_NeverStartsInThePast(int nowHour, int nowMinute, int? expectedStartMinuteOfDay)
    {
        var input = Trip(480, Poi(1, 120), Poi(2, 120), Poi(3, 120));
        var now = Local(nowHour, nowMinute);

        var result = await Analyze(input, FarApart(), now);

        var starts = result.Options
            .Where(option => option.Kind == PlanOptionKind.StartEarlier)
            .Select(option => option.StartAtUtc)
            .ToArray();
        starts.Should().Equal(expectedStartMinuteOfDay is { } minute
            ? new[] { Local(0, 0).AddMinutes(minute) }
            : []);
        result.Options.Should().OnlyContain(option => option.StartAtUtc >= now.AddMinutes(15));
        await AssertEveryOfferCanBeCreated(input, result, FarApart(), now.AddMinutes(15));
    }

    // UC-10 D4 (2026-12-22): a chosen place of unknown price fits a budget; only the known prices count.
    [Fact]
    public async Task UnknownCostWithBudget_Fits()
    {
        var input = Trip(480, Poi(1, 60), Poi(2, 60) with { EstimatedVisitCost = null }) with { BudgetVnd = 500_000m };

        var result = await Analyze(input, new Roads(5));

        result.Feasible.Should().BeTrue();
        result.BlockedPlaces.Should().BeEmpty();
    }

    [Fact]
    public async Task OverBudget_WithAnUnknownPrice_OffersTheKnownTotal()
    {
        var input = Trip(480, Poi(1, 60), Poi(2, 60) with { EstimatedVisitCost = null }) with { BudgetVnd = 50_000m };

        var result = await Analyze(input, new Roads(5));

        var raise = result.Options.Should().ContainSingle(option => option.Kind == PlanOptionKind.IncreaseBudget).Subject;
        raise.BudgetVnd.Should().Be(60_000m);
        await AssertEveryOfferCanBeCreated(input, result, new Roads(5), DayBefore);
    }

    [Fact]
    public async Task OverBudget_OffersTheNeededBudget()
    {
        var input = Trip(480, Poi(1, 60), Poi(2, 60)) with { BudgetVnd = 100_000m };

        var result = await Analyze(input, new Roads(5));

        result.BlockedPlaces.Should().BeEmpty();
        result.Options.Select(option => option.Kind).Should().Equal(
            PlanOptionKind.DropPlaces, PlanOptionKind.DropPlaces, PlanOptionKind.IncreaseBudget);
        var raise = result.Options[^1];
        raise.BudgetVnd.Should().Be(120_000m);
        raise.MandatoryPoiIds.Should().Equal(1, 2);
        raise.AvailableMinutes.Should().Be(480);
        await AssertEveryOfferCanBeCreated(input, result, new Roads(5), DayBefore);
    }

    /// <summary>90 minutes on every road: one place needs 355 of the 480 minutes and two need 575.</summary>
    [Fact]
    public async Task TwoDropsNeeded_StillOffersAnOption()
    {
        var input = Trip(480, Poi(1, 120), Poi(2, 120), Poi(3, 120));

        var result = await Analyze(input, new Roads(90));

        var drops = result.Options.Where(option => option.Kind == PlanOptionKind.DropPlaces).ToArray();
        drops.Should().NotBeEmpty();
        drops.Should().OnlyContain(option => option.DroppedPoiIds.Count == 2 && option.MandatoryPoiIds.Count == 1);
        await AssertEveryOfferCanBeCreated(input, result, new Roads(90), DayBefore);
    }

    [Fact]
    public async Task Drops_AreTheThreeThatReturnEarliest()
    {
        // 355 minutes of window; any three of the four places fit.
        var input = Trip(355, Poi(1, 45), Poi(2, 90), Poi(3, 75), Poi(4, 60));

        var result = await Analyze(input, new Roads(5));

        var drops = result.Options.Where(option => option.Kind == PlanOptionKind.DropPlaces).ToArray();
        drops.Select(option => option.DroppedPoiIds.Single()).Should().Equal(2, 3, 4);
        drops.Should().BeInAscendingOrder(option => option.EndAtUtc);
    }

    [Fact]
    public async Task OnePlaceThatDoesNotFit_IsNeverDropped()
    {
        var result = await Analyze(Trip(120, Poi(1, 240)), new Roads(5));

        result.Options.Should().NotContain(option => option.Kind == PlanOptionKind.DropPlaces);
        result.Options.Should().Contain(option => option.Kind == PlanOptionKind.EndLater);
    }

    [Fact]
    public async Task EndLater_ReturnsOnAQuarterHour()
    {
        // 15 + 150 + 30 (rest) + 15 + 150 + 20 = 380 minutes, so a trip starting at 08:07 is back at 14:27.
        var input = Trip(300, Poi(1, 150), Poi(2, 150)) with { StartAtUtc = Local(8, 7) };

        var result = await Analyze(input, new Roads(5));

        var endLater = result.Options.Single(option => option.Kind == PlanOptionKind.EndLater);
        var windowEnd = TimeZoneInfo.ConvertTime(endLater.StartAtUtc.AddMinutes(endLater.AvailableMinutes), Vietnam);
        (windowEnd.Minute % 15).Should().Be(0);
        windowEnd.Should().BeOnOrAfter(endLater.EndAtUtc);
        await AssertEveryOfferCanBeCreated(input, result, new Roads(5), DayBefore);
    }

    /// <summary>From 20:00 only 239 minutes are left in the day and the two places need 290.</summary>
    [Fact]
    public async Task EndLater_NeverCrossesMidnight()
    {
        var input = Trip(180, Poi(1, 120), Poi(2, 120)) with { StartAtUtc = Local(20, 0) };

        var result = await Analyze(input, new Roads(5));

        result.RequiredMinutes.Should().BeNull();
        result.BlockedPlaces.Should().BeEmpty();
        result.Options.Should().NotContain(option => option.Kind == PlanOptionKind.EndLater);
        result.Options.Should().Contain(option => option.Kind == PlanOptionKind.DropPlaces);
    }

    /// <summary>Production runs the CSP: trials still use the heuristic, with the production buffers.</summary>
    [Fact]
    public async Task Trials_UseTheHeuristicWithTheConfiguredBuffers()
    {
        var options = new SchedulingGenerationOptions
        {
            TransitionBufferMinutes = 20,
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility, TimeLimitMilliseconds = 0 },
        };

        var result = await new PlanFeasibilityAnalyzer(new Roads(5), options, DayBefore)
            .AnalyzeAsync(Trip(270, Poi(1, 120), Poi(2, 120)), CancellationToken.None);

        // 25 + 120 + 25 + 120 + 25; no rest after the last visit.
        result.RequiredMinutes.Should().Be(315);
        result.Options.Should().Contain(option => option.Kind == PlanOptionKind.EndLater);
    }

    [Fact]
    public async Task TrialRuns_AreNotRecorded()
    {
        var closesEarly = Poi(1, 120) with
        {
            OpeningHours = [new GenerationOpeningHours(2, new TimeOnly(0, 0), new TimeOnly(9, 50))],
        };
        var farPlaces = Trip(480, Poi(1, 120), Poi(2, 120), Poi(3, 120)) with { BudgetVnd = 100_000m };
        using var parent = new Activity(nameof(TrialRuns_AreNotRecorded)).Start();
        var traceId = parent.TraceId;
        var recorded = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SchedulingSolverDiagnostics.ActivitySourceName
                || source.Name == RouteOptimizationDiagnostics.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.TraceId == traceId
                ? ActivitySamplingResult.AllDataAndRecorded
                : ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == traceId)
                {
                    recorded.Add(activity.Source.Name);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        await Analyze(Trip(480, closesEarly), new Roads(5));
        await Analyze(farPlaces, FarApart());
        await ShorterVisitFitter.TryFitAsync(
            Trip(270, Poi(1, 120), Poi(2, 120)), new Roads(5), new SchedulingGenerationOptions(), CancellationToken.None);

        recorded.Should().BeEmpty();

        await new ItineraryGenerationService(new Roads(5)).GenerateAsync(Trip(480, Poi(1, 60)));

        recorded.Should().Equal(
            SchedulingSolverDiagnostics.ActivitySourceName, RouteOptimizationDiagnostics.ActivitySourceName);
    }

    [Fact]
    public async Task ReusesOneMatrix()
    {
        var points = new[]
        {
            new RoutePoint(16m, 108m), new RoutePoint(16.1m, 108m, 1), new RoutePoint(16.2m, 108m, 2),
            new RoutePoint(16m, 108m),
        };
        var minutes = new int[,] { { 0, 11, 12, 0 }, { 21, 0, 23, 24 }, { 31, 32, 0, 34 }, { 0, 42, 43, 0 } };
        var unreachable = new bool[4, 4];
        unreachable[1, 2] = true;
        var subset = new SubsetRouteDurationProvider(points, RouteDurationMatrix.Create(minutes, unreachable));

        var matrix = await subset.GetMatrixAsync(
            [points[0], points[2], points[1], points[3]], TransportMode.Motorbike, CancellationToken.None);

        matrix.PointCount.Should().Be(4);
        matrix.GetMinutes(0, 1).Should().Be(12);
        matrix.GetMinutes(1, 2).Should().Be(32);
        matrix.GetMinutes(2, 0).Should().Be(21);
        matrix.IsReachable(2, 1).Should().BeFalse();
        await FluentActions
            .Awaiting(() => subset.GetMatrixAsync(
                [new RoutePoint(17m, 108m, 9)], TransportMode.Motorbike, CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task DropPlaces_PrefersKeepingPrimaryExplorationPoiOverDroppingIt()
    {
        // Primary POI 7 (like Bà Nà Hills: 300m) + 3 shorter POIs (90m each) in a 420m window:
        // Dropping 1 place cannot fit if primary (300m) is kept, whereas dropping primary (1 drop) fits all 3 short POIs.
        // Keeping primary alone (dropping 3) fits in 420m, so it must be offered first instead of only dropping primary.
        var primary = Poi(7, 300);
        var input = Trip(420, primary, Poi(1, 90), Poi(2, 90), Poi(3, 90));

        var result = await Analyze(input, new Roads(10), primaryPoiId: 7);

        var dropOptions = result.Options.Where(option => option.Kind == PlanOptionKind.DropPlaces).ToArray();
        dropOptions.Should().NotBeEmpty();
        dropOptions[0].MandatoryPoiIds.Should().Contain(7);
        dropOptions[0].DroppedPoiIds.Should().NotContain(7);
        await AssertEveryOfferCanBeCreated(input, result, new Roads(10), DayBefore);
    }

    [Fact]
    public async Task DropPlaces_OrdersKeepPrimaryFirstAtSameDropCount()
    {
        // Primary POI 7 (240m) + two shorter POIs (120m each) in a 480m window:
        // All 3 need ~580m (> 480m). Dropping 1 place works for [7, 1] (~465m), [7, 2] (~465m), or [1, 2] (~345m);
        // [1, 2] ends earliest, but keeping primary 7 must rank first.
        var input = Trip(480, Poi(7, 240), Poi(1, 120), Poi(2, 120));

        var result = await Analyze(input, new Roads(10), primaryPoiId: 7);

        var dropOptions = result.Options.Where(option => option.Kind == PlanOptionKind.DropPlaces).ToArray();
        dropOptions.Should().NotBeEmpty();
        dropOptions[0].MandatoryPoiIds.Should().Contain(7);
        dropOptions[0].DroppedPoiIds.Should().HaveCount(1).And.NotContain(7);
    }

    private static Task<PlanFeasibility> Analyze(
        GenerationInput input,
        Roads roads,
        DateTimeOffset? now = null,
        long? primaryPoiId = null) =>
        new PlanFeasibilityAnalyzer(roads, new SchedulingGenerationOptions(), now ?? DayBefore)
            .AnalyzeAsync(input, CancellationToken.None, primaryPoiId);

    /// <summary>Creates each offer the way production does: the weighted CSP, and shortening only when asked for.</summary>
    private static async Task AssertEveryOfferCanBeCreated(
        GenerationInput chosen, PlanFeasibility result, Roads roads, DateTimeOffset now)
    {
        var production = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
        };
        result.Options.Should().NotBeEmpty();
        foreach (var option in result.Options)
        {
            option.StartAtUtc.Should().BeOnOrAfter(now);
            option.AvailableMinutes.Should().BeInRange(
                SchedulingRequest.MinAvailableMinutes, SchedulingRequest.MaxNewTripMinutes);
            var input = chosen with
            {
                StartAtUtc = option.StartAtUtc,
                AvailableMinutes = option.AvailableMinutes,
                BudgetVnd = option.BudgetVnd,
                MandatoryPoiIds = option.MandatoryPoiIds.ToArray(),
                Candidates = chosen.Candidates
                    .Where(candidate => option.MandatoryPoiIds.Contains(candidate.Id))
                    .ToArray(),
            };
            var weighted = new WeightedRequestInputsFactory().Create(input.Candidates, profile: null, input);
            if (option.AllowShorterVisits)
            {
                input = await ShorterVisitFitter.ShortenChosenAsync(input, roads, production, CancellationToken.None);
            }

            var plan = await new ItineraryGenerationService(roads, production).GenerateAsync(input, weighted);

            plan.IsSuccess.Should().BeTrue($"the {option.Kind} offer must be creatable");
            var offered = option.ShortenedVisits.ToDictionary(visit => visit.PoiId, visit => visit.ToMinutes);
            foreach (var visit in plan.Value.Items.Where(item => item.Kind == ItineraryItemKind.Visit))
            {
                var poiId = visit.PointOfInterestId!.Value;
                (visit.PlannedDepartureUtc - visit.PlannedArrivalUtc).TotalMinutes.Should().Be(
                    offered.GetValueOrDefault(
                        poiId, chosen.Candidates.Single(candidate => candidate.Id == poiId).VisitDurationMinutes),
                    $"place {poiId} of the {option.Kind} offer");
            }
        }
    }

    private static DateTimeOffset Local(int hour, int minute) =>
        new DateTimeOffset(2026, 11, 10, hour, minute, 0, TimeSpan.FromHours(7)).ToUniversalTime();

    private static GenerationInput Trip(int availableMinutes, params GenerationCandidate[] places) =>
        new(Local(8, 0), Vietnam, new RoutePoint(16m, 108m), new RoutePoint(16m, 108m), availableMinutes,
            TransportMode.Motorbike, RestPreference.Auto, null, places, places.Select(place => place.Id).ToArray());

    private static GenerationCandidate Poi(long id, int visitMinutes) =>
        new(id, $"Museum {id}", new RoutePoint(16m + (id / 100m), 108m, id), visitMinutes, 60_000m,
            [Hours(2, 0, 23)], CategoryName: "Museum");

    private static GenerationOpeningHours Hours(byte day, int open, int close) =>
        new(day, new TimeOnly(open, 0), new TimeOnly(close, 59));

    /// <summary>90 minutes between two places, 5 between a place and the start or end.</summary>
    private static Roads FarApart() => new((from, to) => from.PoiId is null || to.PoiId is null ? 5 : 90);

    /// <summary>Road minutes between two points; null means there is no road.</summary>
    private sealed class Roads(Func<RoutePoint, RoutePoint, int?> minutes) : IRouteDurationProvider
    {
        public Roads(int everyLeg)
            : this((_, _) => everyLeg)
        {
        }

        public List<IReadOnlyList<RoutePoint>> Requests { get; } = [];

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode transportMode, CancellationToken cancellationToken)
        {
            Requests.Add(points.ToArray());
            var durations = new int[points.Count, points.Count];
            var unreachable = new bool[points.Count, points.Count];
            for (var from = 0; from < points.Count; from++)
            {
                for (var to = 0; to < points.Count; to++)
                {
                    if (points[from] == points[to])
                    {
                        continue;
                    }

                    var leg = minutes(points[from], points[to]);
                    unreachable[from, to] = leg is null;
                    durations[from, to] = leg ?? 0;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations, unreachable));
        }
    }
}