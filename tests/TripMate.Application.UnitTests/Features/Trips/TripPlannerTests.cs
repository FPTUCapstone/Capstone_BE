using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.RecommendationFeedback.Derived;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Trips.Common;
using TripMate.Application.Features.Trips.Create;
using TripMate.Application.Features.Trips.Planning;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Trips;

public sealed class TripPlannerTests
{
    internal sealed class CountingRankingProvider : IPoiRankingProvider
    {
        public int Calls { get; private set; }

        public Task<Result<PoiRankingResult>> RankAsync(PoiRankingRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Result.Success(new PoiRankingResult(
                request.Candidates.Select(candidate => new PoiRankingItem(candidate.PoiId, 0.5m, null)).ToArray())));
        }
    }

    private static TripPlanner Planner(
        TestDbContext dbContext,
        IRouteDurationProvider routing,
        CountingRankingProvider? provider = null,
        WeightedRequestInputsFactory? weightedInputsFactory = null) =>
        new(
            dbContext,
            routing,
            new PoiRankingOrchestrator(
                new PersonalBehaviorFeatureAggregator(dbContext),
                provider ?? new CountingRankingProvider(),
                new PersonalizationRankingOptions(),
                provider is not null,
                NullLogger<PoiRankingOrchestrator>.Instance),
            weightedInputsFactory: weightedInputsFactory);

    private static Task<bool> KeepLease(CancellationToken cancellationToken) => Task.FromResult(true);

    private static async Task<long[]> SeedAsync(
        TestDbContext dbContext,
        int count,
        decimal? cost = 0m,
        int visitMinutes = 60,
        byte[]? openDays = null)
    {
        var ids = new long[count];
        for (var index = 0; index < count; index++)
        {
            var poi = await TripTestData.SeedPoiAsync(
                dbContext,
                $"Place {Guid.NewGuid():N}",
                latitude: 16.05m + (index * 0.001m),
                cost: cost,
                visitMinutes: visitMinutes,
                openDays: openDays);
            ids[index] = poi.Id;
        }

        return ids;
    }

    private static IEnumerable<long> VisitIds(TripPlan plan) =>
        plan.Days.SelectMany(day => day.Plan.Items)
            .Where(item => item.Kind == ItineraryItemKind.Visit)
            .Select(item => item.PointOfInterestId!.Value);

    [Fact]
    public async Task FourDays_UsesAtMost3000Elements_AndAtMost25PointsPerCall()
    {
        await using var dbContext = TestDbContext.Create();
        var ids = await SeedAsync(dbContext, 100);
        var routing = new TripTestData.RecordingRouting();
        var command = TripTestData.Command(4) with { MandatoryPoiIds = ids.Take(12).ToArray() };

        var result = await Planner(dbContext, routing).PlanAsync(command, KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        routing.Elements.Should().BeLessThanOrEqualTo(3000);
        routing.PointCounts.Should().OnlyContain(count => count <= 25);
    }

    [Fact]
    public async Task FourDays_NoPoiAppearsTwice_AndEveryChosenPlaceIsScheduled()
    {
        await using var dbContext = TestDbContext.Create();
        var ids = await SeedAsync(dbContext, 40);
        var chosen = ids.Take(8).ToArray();
        var command = TripTestData.Command(4) with { MandatoryPoiIds = chosen };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        VisitIds(result.Value).Should().OnlyHaveUniqueItems().And.Contain(chosen);
        result.Value.Days.Should().HaveCount(4);
    }

    // UC-10 phase 2 (A2, R2): the pace scales the places the system suggests, not the ones the traveler chose.
    [Theory]
    [InlineData(TravelerPace.Relaxed, 70)]
    [InlineData(TravelerPace.Moderate, 60)]
    [InlineData(TravelerPace.Fast, 60)]
    public async Task Plan_ScalesSuggestionsByPace_ButNotChosenPlaces(TravelerPace pace, int expectedSuggestionMinutes)
    {
        await using var dbContext = TestDbContext.Create();
        var ids = await SeedAsync(dbContext, 30);
        var chosen = ids.Take(3).ToArray();
        var profile = TravelerProfile.CreateEmpty(5, TripTestData.Now);
        profile.ReplacePreferences(null, null, pace, null, null, TripTestData.Now);
        dbContext.TravelerProfiles.Add(profile);
        await dbContext.SaveChangesAsync();
        var factory = new WeightedRequestInputsFactory(new PersonalParamsFactory(Options.Create(new PersonalizationOptions
        {
            VisitDurationFactor = new Dictionary<TravelerPace, double>
            {
                [TravelerPace.Relaxed] = 1.2,
                [TravelerPace.Moderate] = 1.0,
                [TravelerPace.Fast] = 1.0,
            },
        })));
        var command = TripTestData.Command(2) with { MandatoryPoiIds = chosen };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting(), weightedInputsFactory: factory)
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var visits = result.Value.Days
            .SelectMany(day => day.Plan.Items)
            .Where(item => item.Kind == ItineraryItemKind.Visit)
            .ToArray();
        var chosenVisits = visits.Where(item => chosen.Contains(item.PointOfInterestId!.Value)).ToArray();
        var suggestedVisits = visits.Where(item => !chosen.Contains(item.PointOfInterestId!.Value)).ToArray();
        chosenVisits.Should().HaveCount(3);
        suggestedVisits.Should().NotBeEmpty("the days have room for suggestions");
        chosenVisits.Should().OnlyContain(item => (item.PlannedDepartureUtc - item.PlannedArrivalUtc).TotalMinutes == 60);
        suggestedVisits.Should().OnlyContain(item =>
            (item.PlannedDepartureUtc - item.PlannedArrivalUtc).TotalMinutes == expectedSuggestionMinutes);
    }

    [Fact]
    public async Task Ranking_IsCalledOnce()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedAsync(dbContext, 12);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(5, "[\"culture\"]", TripTestData.Now));
        await dbContext.SaveChangesAsync();
        var provider = new CountingRankingProvider();

        var result = await Planner(dbContext, new TripTestData.RecordingRouting(), provider)
            .PlanAsync(TripTestData.Command(3), KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        provider.Calls.Should().Be(1);
    }

    [Fact]
    public async Task DayTooShortForItsPlaces_MovesThemToARoomierDay()
    {
        await using var dbContext = TestDbContext.Create();
        var ids = await SeedAsync(dbContext, 4, visitMinutes: 90);
        var command = TripTestData.Command() with
        {
            Days = [new TripDayHours(new TimeOnly(8, 0), new TimeOnly(11, 0)), new TripDayHours()],
            MandatoryPoiIds = ids,
        };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Days[0].ChosenIds.Should().HaveCount(1);
        result.Value.Days[1].ChosenIds.Should().HaveCount(3);
    }

    [Fact]
    public async Task NoDayHoldsThePlaces_GivesOvertimeDraft()
    {
        await using var dbContext = TestDbContext.Create();
        var ids = await SeedAsync(dbContext, 4, visitMinutes: 90);
        var shortDay = new TripDayHours(new TimeOnly(8, 0), new TimeOnly(10, 0));
        var command = TripTestData.Command() with { Days = [shortDay, shortDay], MandatoryPoiIds = ids };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Days.Should().Contain(day =>
            day.Plan.EndAtUtc > day.Frame.StartAtUtc.AddMinutes(day.Frame.AvailableMinutes));
    }

    [Fact]
    public async Task OvertimeDraftWithSpareTime_IsNotFilledWithSuggestions()
    {
        await using var dbContext = TestDbContext.Create();
        // Both chosen places open only on the first day; one of them cannot fit before midnight and is left out.
        byte[] firstDayOnly = [(byte)TripTestData.StartDate.DayOfWeek];
        var tooLong = await SeedAsync(dbContext, 1, visitMinutes: 1000, openDays: firstDayOnly);
        var brief = await SeedAsync(dbContext, 1, openDays: firstDayOnly);
        await SeedAsync(dbContext, 12);
        var command = TripTestData.Command() with { MandatoryPoiIds = [.. tooLong, .. brief] };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var firstDay = result.Value.Days[0].Plan;
        // As for a single day: spare time is offered to the traveler, never filled by itself.
        firstDay.Items.Should().NotContain(item => item.AddedByFill);
        firstDay.Items.Where(item => item.Kind == ItineraryItemKind.Visit)
            .Select(item => item.PointOfInterestId!.Value)
            .Should().Equal(brief);
    }

    /// <summary>
    /// QA 2026-12-18 (BUG-08): a day late only because its place opens at 17:00 had seven empty hours before it. They are
    /// filled with suggestions, and the traveler is not back any later.
    /// </summary>
    [Fact]
    public async Task OvertimeDraftWaitingForAPlaceToOpen_FillsTheWait_WithoutEndingLater()
    {
        await using var dbContext = TestDbContext.Create();
        var market = await SeedLateMarketAsync(dbContext);
        await SeedAsync(dbContext, 12);
        var hours = new TripDayHours(new TimeOnly(8, 0), new TimeOnly(18, 0));
        var command = TripTestData.Command() with { Days = [hours, hours], MandatoryPoiIds = [market] };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var day = result.Value.Days.Single(item => item.ChosenIds.Contains(market)).Plan;
        var visits = day.Items.Where(item => item.Kind == ItineraryItemKind.Visit).ToArray();
        visits.Should().HaveCountGreaterThan(1);
        day.EndAtUtc.Should().BeAfter(result.Value.Days[0].Frame.StartAtUtc.AddMinutes(600), "the market alone ends after 18:00");
        // Opens 17:00, 90 minutes, 10 minutes of road and the 15-minute return buffer: 18:55 local, as without suggestions.
        day.EndAtUtc.TimeOfDay.Should().BeLessThanOrEqualTo(new TimeSpan(11, 55, 0));
        visits.Single(item => item.PointOfInterestId == market).IsMandatory.Should().BeTrue();
    }

    private static async Task<long> SeedLateMarketAsync(TestDbContext dbContext)
    {
        var category = PoiCategory.Create("Shopping", null);
        var market = PointOfInterest.Create(
            category, "Chợ đêm", 16.05m, 108.21m, 1, TripTestData.Now, averageVisitDurationMinutes: 90);
        market.ConfigurePlanningMetadata(0m, "https://example.com/poi", TripTestData.Now);
        foreach (var day in Enumerable.Range(0, 7))
        {
            market.AddOpeningHour(PoiOpeningHour.Create((byte)day, new TimeOnly(17, 0), new TimeOnly(23, 0), false));
        }

        dbContext.PointsOfInterest.Add(market);
        await dbContext.SaveChangesAsync();
        return market.Id;
    }

    [Fact]
    public async Task ChosenPlaceClosedAllDays_IsOnNoDay()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedAsync(dbContext, 6);
        var closed = await SeedAsync(dbContext, 1, openDays: [6]);
        var command = TripTestData.Command() with { MandatoryPoiIds = closed };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Days.SelectMany(day => day.ChosenIds).Should().BeEmpty();
        VisitIds(result.Value).Should().NotContain(closed[0]);
    }

    [Fact]
    public async Task NotEnoughPlacesForEveryDay_FailsWithDayNo()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedAsync(dbContext, 1);

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(TripTestData.Command(), KeepLease, CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        result.ErrorMetadata!["dayNo"].Should().Be(2);
        result.ErrorMessage.Should().Be("Ngày 2: Không có địa điểm nào dùng được cho ngày này.");
    }

    [Theory]
    [InlineData("not accommodation")]
    [InlineData("also chosen")]
    [InlineData("missing")]
    public async Task UnusableLodging_Fails(string kind)
    {
        await using var dbContext = TestDbContext.Create();
        var ids = await SeedAsync(dbContext, 6);
        var command = TripTestData.Command() with
        {
            LodgingPoiId = kind == "missing" ? 999_999 : ids[0],
            MandatoryPoiIds = kind == "also chosen" ? [ids[0]] : [],
        };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.ErrorCode.Should().Be(TripErrorCodes.LodgingUnavailable);
    }

    [Fact]
    public async Task BudgetBelowChosenCost_Fails()
    {
        await using var dbContext = TestDbContext.Create();
        var ids = await SeedAsync(dbContext, 6, cost: 100_000m);
        var command = TripTestData.Command() with { MandatoryPoiIds = ids.Take(3).ToArray(), BudgetVnd = 200_000m };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        result.ErrorMessage.Should().Be("Các địa điểm đã chọn vượt quá ngân sách của chuyến đi.");
    }

    // UC-10 D4 (2026-12-22): a chosen place whose price is unknown is planned; its price is not counted.
    [Fact]
    public async Task ChosenPlacesWithUnknownPrice_AreNotRefusedByTheBudget()
    {
        await using var dbContext = TestDbContext.Create();
        var ids = await SeedAsync(dbContext, 6, cost: null);
        var command = TripTestData.Command() with { MandatoryPoiIds = ids.Take(3).ToArray(), BudgetVnd = 200_000m };

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(command, KeepLease, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        VisitIds(result.Value).Should().Contain(ids.Take(3));
    }

    [Fact]
    public async Task NoPlaceInTheArea_AndNoneChosen_FailsInVietnamese()
    {
        await using var dbContext = TestDbContext.Create();

        var result = await Planner(dbContext, new TripTestData.RecordingRouting())
            .PlanAsync(TripTestData.Command(), KeepLease, CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        result.ErrorMessage.Should().Be("Không tìm thấy địa điểm phù hợp trong khu vực đã chọn.");
    }

    [Fact]
    public async Task LeaseLostAfterRanking_CallsNoRouting()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedAsync(dbContext, 12);
        var routing = new TripTestData.RecordingRouting();

        var result = await Planner(dbContext, routing)
            .PlanAsync(TripTestData.Command(), _ => Task.FromResult(false), CancellationToken.None);

        result.ErrorCode.Should().Be(SchedulingErrorCodes.GenerationTemporarilyUnavailable);
        routing.PointCounts.Should().BeEmpty();
    }

    [Fact]
    public async Task LeaseLostBeforeDay2_Stops()
    {
        await using var dbContext = TestDbContext.Create();
        await SeedAsync(dbContext, 12);
        var routing = new TripTestData.RecordingRouting();
        var renewals = 0;

        var result = await Planner(dbContext, routing)
            .PlanAsync(TripTestData.Command(3), _ => Task.FromResult(++renewals < 3), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        routing.PointCounts.Should().HaveCount(1);
    }
}