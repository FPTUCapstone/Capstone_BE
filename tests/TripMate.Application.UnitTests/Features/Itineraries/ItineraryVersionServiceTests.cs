using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.AdjustItems;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.List;
using TripMate.Application.Features.Itineraries.Regenerate;
using TripMate.Application.Features.Itineraries.Suggestions;
using TripMate.Application.Features.PointsOfInterest.ExternalReviews;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class ItineraryVersionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Regenerate_UsesSchedulingRequestAsTheMutationLockResource()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAfterTwoUnrelatedRequestsAsync(dbContext);
        var itinerary = await AddItineraryAsync(dbContext, request);
        var mutationLock = new RecordingItineraryMutationLock();
        var handler = new RegenerateItineraryCommandHandler(
            dbContext,
            new ItineraryAccessService(dbContext),
            new ItineraryVersionService(dbContext, new FixedRouteDurationProvider()),
            mutationLock,
            new FakeDateTimeProvider { UtcNow = Now });

        _ = await handler.Handle(
            new RegenerateItineraryCommand(itinerary.Id, request.TravelerUserId, Guid.NewGuid()),
            CancellationToken.None);

        mutationLock.AcquiredResources.Should().Equal(request.Id);
        request.Id.Should().NotBe(itinerary.Id);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_UsesSavedTravelerInterestTagsToRankOptionalPois()
    {
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var request = await AddRequestAsync(dbContext, travelerUserId);
        var original = await AddItineraryAsync(dbContext, request);
        var preferred = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Preferred museum");
        _ = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other attraction");
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(
            travelerUserId,
            "[\"culture\"]",
            Now));
        await dbContext.SaveChangesAsync();

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items
            .Where(item => item.PointOfInterestId.HasValue)
            .Select(item => item.PointOfInterestId)
            .Should().StartWith(preferred.Id);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_SuggestsAnotherPlaceInsteadOfTheCurrentStop()
    {
        // Only one five-hour visit fits the eight-hour trip, and the current one is the best ranked.
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var request = await AddRequestAsync(dbContext, travelerUserId);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum", visitMinutes: 300);
        var other = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other park", visitMinutes: 300);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(travelerUserId, "[\"culture\"]", Now));
        var original = await AddItineraryAsync(dbContext, request, current.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(other.Id);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_InWeightedUtilityMode_SuggestsAnotherPlaceWithoutThrowing()
    {
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var request = await AddRequestAsync(dbContext, travelerUserId);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum", visitMinutes: 300);
        var other = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other park", visitMinutes: 300);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(travelerUserId, "[\"culture\"]", Now));
        var original = await AddItineraryAsync(dbContext, request, current.Id);
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
        };

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider(),
                options,
                new TimeOfDayOptions { Enabled = false })
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(other.Id);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_InWeightedUtilityMode_ColdStartUsesPreviousStopToFillAvailableTime()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var previous = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Previous museum", visitMinutes: 60);
        var newPoi = await AddPlanningReadyPoiAsync(dbContext, "Nature", "New park", visitMinutes: 60);
        var original = await AddItineraryAsync(dbContext, request, previous.Id);
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
        };

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider(),
                options,
                new TimeOfDayOptions { Enabled = false })
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(newPoi.Id, previous.Id);
    }

    [Theory]
    [InlineData("nature")]
    [InlineData("culture")]
    public async Task CreateRegeneratedVersion_InWeightedUtilityMode_WithPreferencesUsesPreviousStopToFillAvailableTime(
        string interestTag)
    {
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var request = await AddRequestAsync(dbContext, travelerUserId);
        var previous = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Previous museum", visitMinutes: 60);
        var newPoi = await AddPlanningReadyPoiAsync(dbContext, "Nature", "New park", visitMinutes: 60);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(travelerUserId, $"[\"{interestTag}\"]", Now));
        var original = await AddItineraryAsync(dbContext, request, previous.Id);
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
        };

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider(),
                options,
                new TimeOfDayOptions { Enabled = false })
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(newPoi.Id, previous.Id);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_InWeightedUtilityMode_WhenNoOtherPlaceFits_ReturnsNoAlternative()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var only = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Only museum");
        var original = await AddItineraryAsync(dbContext, request, only.Id);
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
        };

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider(),
                options,
                new TimeOfDayOptions { Enabled = false })
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ItineraryErrorCodes.NoAlternative);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_InWeightedUtilityMode_WhenOnlyTheVisitOrderWouldChange_ReturnsNoAlternative()
    {
        // Both places have been suggested, so they share one tier and the solver may swap their order.
        // The same places in another order are not an alternative for the traveler.
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var previous = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Previous museum", visitMinutes: 60);
        var newPoi = await AddPlanningReadyPoiAsync(dbContext, "Nature", "New park", visitMinutes: 60);
        var original = await AddItineraryAsync(dbContext, request, previous.Id);
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
        };
        ItineraryVersionService Service() => new(
            dbContext,
            new FixedRouteDurationProvider(),
            options,
            new TimeOfDayOptions { Enabled = false });

        var first = await Service().CreateRegeneratedVersionAsync(original, request, CancellationToken.None);
        await dbContext.SaveChangesAsync();
        var second = await Service().CreateRegeneratedVersionAsync(first.Value, request, CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        VisitIds(first.Value).Should().BeEquivalentTo(new[] { previous.Id, newPoi.Id });
        second.IsFailure.Should().BeTrue();
        second.ErrorCode.Should().Be(ItineraryErrorCodes.NoAlternative);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_PrefersAPlaceNeverSuggestedOverOneFromAnEarlierVersion()
    {
        // v1 showed the museum, v2 (current) the park: v3 must not bounce back to the museum
        // while the garden has not been suggested yet.
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var request = await AddRequestAsync(dbContext, travelerUserId);
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Museum v1", visitMinutes: 300);
        var park = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Park v2", visitMinutes: 300);
        var garden = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Garden never shown", visitMinutes: 300);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(travelerUserId, "[\"culture\"]", Now));
        _ = await AddItineraryAsync(dbContext, request, version: 1, museum.Id);
        var current = await AddItineraryAsync(dbContext, request, version: 2, park.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(current, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(garden.Id);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_ReusesCurrentStopsToFillTimeLeft()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum");
        var other = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other park");
        var original = await AddItineraryAsync(dbContext, request, current.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().BeEquivalentTo([other.Id, current.Id]);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_WhenNoOtherPlaceFits_KeepsTheCurrentVersion()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var only = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Only museum");
        var original = await AddItineraryAsync(dbContext, request, only.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ItineraryErrorCodes.NoAlternative);
        result.ErrorMessage.Should().Be(
            "Không còn địa điểm nào khác phù hợp với thời gian, khu vực và ngân sách của chuyến đi. "
            + "Lịch trình hiện tại đã là phương án tốt nhất.");
        dbContext.ChangeTracker.Entries<Itinerary>()
            .Should().NotContain(entry => entry.State == EntityState.Added);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_PersistsRoadDurationForTheNextItineraryItem()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request);
        _ = await AddPlanningReadyPoiAsync(dbContext, "Culture", "First stop");
        _ = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Second stop");

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items
            .OrderBy(item => item.SequenceNo)
            .First()
            .TravelDurationToNextMinutes
            .Should().Be(10);
    }

    [Theory]
    [InlineData(PoiCategoryNames.FoodAndDrink)]
    [InlineData("Cafe")]
    public async Task CreateRegeneratedVersion_NeverAutoSchedulesFoodAndDrink(string categoryName)
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request);
        var restaurant = await AddPlanningReadyPoiAsync(dbContext, categoryName, "Mi Quang Ba Mua");
        _ = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.PointOfInterestId).Should().NotContain(restaurant.Id);
    }

    /// <summary>ADR-002 (G2): a regenerated version records the solver that produced it.</summary>
    [Fact]
    public async Task CreateRegeneratedVersion_RecordsHowTheNewScheduleWasProduced()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum", visitMinutes: 300);
        await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other park", visitMinutes: 300);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(42, "[\"culture\"]", Now));
        var original = await AddItineraryAsync(dbContext, request, 1, current.Id);

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider(),
                new SchedulingGenerationOptions { SolverMode = SchedulingSolverMode.Csp })
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.SolverOutcome.Should().Be(SchedulingSolverOutcomes.Csp);
        result.Value.ObjectiveMode.Should().Be(nameof(ObjectiveMode.Lexicographic));
        result.Value.SearchCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task CreateRegeneratedVersion_WhenTheCspTimesOutWithoutAPlan_ReportsARetryableTimeout()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "All-day museum", visitMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, 1, current.Id);

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider(),
                new SchedulingGenerationOptions
                {
                    SolverMode = SchedulingSolverMode.Csp,
                    Csp = new CspOptions { TimeLimitMilliseconds = 0 },
                })
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ItineraryErrorCodes.GenerationTimedOut);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_PreservesMandatoryFoodAndDrinkStop()
    {
        await using var dbContext = TestDbContext.Create();
        var restaurant = await AddPlanningReadyPoiAsync(
            dbContext,
            PoiCategoryNames.FoodAndDrink,
            "Madame Lan",
            visitMinutes: 60,
            hasShelter: true);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum", visitMinutes: 240);
        var alternative = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Alternative park", visitMinutes: 240);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42, mandatoryPoiIdsJson: $"[{restaurant.Id}]");
        var original = await AddItineraryAsync(dbContext, request, 1, restaurant.Id, current.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Contain(restaurant.Id);
        VisitIds(result.Value).Should().Contain(alternative.Id);
        result.Value.Items.Single(item => item.PointOfInterestId == restaurant.Id).IsMandatory.Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateRegeneratedVersion_ShortensAChosenPlaceOnlyWhenTheTravelerAllowedIt(bool allowShorterVisits)
    {
        await using var dbContext = TestDbContext.Create();
        // 20 minutes out, 480 on site and 25 back do not fit the 480-minute trip.
        var chosen = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Chosen museum", visitMinutes: 480);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Current park");
        var request = await AddRequestAsync(
            dbContext,
            travelerUserId: 42,
            mandatoryPoiIdsJson: $"[{chosen.Id}]",
            allowShorterVisits: allowShorterVisits);
        var original = await AddItineraryAsync(dbContext, request, current.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var item = result.Value.Items.Single(entry => entry.PointOfInterestId == chosen.Id);
        (item.PlannedDepartureUtc!.Value - item.PlannedArrivalUtc!.Value).TotalMinutes
            .Should().Be(allowShorterVisits ? 435 : 480);
        // Without the permission the place keeps its time and the draft is late, as when it was created (QA 2026-12-18).
        (result.Value.ValidToUtc > request.StartAtUtc.AddMinutes(request.AvailableMinutes)).Should().Be(!allowShorterVisits);
    }

    /// <summary>ADR-002 (G2): a version saved from the traveler's own order is not presented as a solver result.</summary>
    [Fact]
    public async Task CreateAdjustedVersion_RecordsTheTravelersOwnOrder()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Dragon Bridge", 16.0612m, 108.2277m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id, bridge.Id);
        new SchedulingProvenance(SchedulingSolverOutcomes.Csp, "WeightedUtility", true).ApplyTo(original);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(bridge.Id), new ItineraryStop(museum.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.SolverOutcome.Should().Be(SchedulingProvenance.ManualOrder);
        result.Value.ObjectiveMode.Should().BeNull();
        result.Value.SearchCompleted.Should().BeNull();
        result.Value.TimeOfDayRefined.Should().BeFalse();
    }

    /// <summary>
    /// Adding a place (e.g. a spare-time suggestion), removing one or changing a stay keeps the places that were
    /// already there in the order the solver chose, so the version keeps the solver's provenance.
    /// </summary>
    [Fact]
    public async Task CreateAdjustedVersion_KeepsSourceProvenance_WhenExistingOrderIsUnchanged()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Dragon Bridge", 16.0612m, 108.2277m);
        var park = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Asia Park", 16.0400m, 108.2250m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id, bridge.Id);
        new SchedulingProvenance(SchedulingSolverOutcomes.Csp, "WeightedUtility", true, TimeOfDayRefined: true).ApplyTo(original);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id), new ItineraryStop(park.Id), new ItineraryStop(bridge.Id, StayMinutes: 30)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.SolverOutcome.Should().Be(SchedulingSolverOutcomes.Csp);
        result.Value.ObjectiveMode.Should().Be("WeightedUtility");
        result.Value.SearchCompleted.Should().BeTrue();
        result.Value.TimeOfDayRefined.Should().BeTrue();
    }

    /// <summary>
    /// UC-10 5.4: the trip starts 09:00 and the two places take 120 minutes each, so a plan with lunch has the break at
    /// 11:20. Regenerate, edit and the evaluation of stops (also from an anchor) keep the traveler's choice.
    /// </summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Regenerate_AdjustAndEvaluate_KeepTheTravelersLunchChoice(bool lunchBreak, int expectedBreaks)
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 120);
        var bridge = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Dragon Bridge", 16.0612m, 108.2277m, visitMinutes: 120);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42, lunchBreak: lunchBreak);
        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id);
        var service = new ItineraryVersionService(dbContext, new FixedRouteDurationProvider());

        var regenerated = await service.CreateRegeneratedVersionAsync(original, request, CancellationToken.None);
        var adjusted = await service.CreateAdjustedVersionAsync(
            original, request, [new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)], CancellationToken.None);
        var evaluated = await service.EvaluateStopVariantsAsync(
            request, [[new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)]], CancellationToken.None);
        var anchored = await service.EvaluateStopVariantsAsync(
            request,
            [[new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)]],
            CancellationToken.None,
            anchor: new EvaluationAnchor(
                Now.AddHours(1),
                new RoutePoint(16.0471m, 108.2068m),
                AvailableMinutes: 480,
                RemainingBudgetVnd: null,
                CandidateRadiusKm: 10m,
                CandidateCenter: new RoutePoint(16.0471m, 108.2068m)));

        regenerated.IsSuccess.Should().BeTrue(regenerated.ErrorMessage);
        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);
        evaluated.Value[0].Plan.Should().NotBeNull();
        anchored.Value[0].Plan.Should().NotBeNull();
        BreaksOf(regenerated.Value).Should().Be(expectedBreaks);
        BreaksOf(adjusted.Value).Should().Be(expectedBreaks);
        evaluated.Value[0].Plan!.Items.Count(item => item.RecommendationReason == RestStopReasons.LunchCode)
            .Should().Be(expectedBreaks);
        anchored.Value[0].Plan!.Items.Count(item => item.RecommendationReason == RestStopReasons.LunchCode)
            .Should().Be(expectedBreaks);
        if (lunchBreak)
        {
            var lunch = adjusted.Value.Items.Single(item => item.Kind == ItineraryItemKind.Rest);
            lunch.PointOfInterestId.Should().BeNull();
            lunch.PlannedArrivalUtc.Should().Be(new DateTimeOffset(2026, 10, 20, 4, 20, 0, TimeSpan.Zero));
            lunch.PlannedDepartureUtc.Should().Be(lunch.PlannedArrivalUtc!.Value.AddMinutes(45));
        }

        static int BreaksOf(Itinerary itinerary) =>
            itinerary.Items.Count(item => item.Kind == ItineraryItemKind.Rest && item.RecommendationReason == RestStopReasons.Lunch);
    }

    [Fact]
    public async Task CreateAdjustedVersion_AcceptsAPlaceThatWasNotInTheItinerary()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Dragon Bridge", 16.0612m, 108.2277m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(museum.Id, bridge.Id);
    }

    [Fact]
    public async Task CreateAdjustedVersion_ChosenPlaceRankedBelowTheMatrixCap_IsStillScheduled()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        for (var index = 0; index < 8; index++)
        {
            _ = await AddPlanningReadyPoiAsync(dbContext, "Culture", $"Filler {index}", 16.0471m + (index / 10_000m), 108.2068m);
        }

        // Most expensive, so it ranks last and falls outside a cap of 6 unless the traveler chose it.
        var chosen = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Chosen gallery", 16.0480m, 108.2070m);
        chosen.ConfigurePlanningMetadata(500_000m, "https://example.com/chosen", Now);
        await dbContext.SaveChangesAsync();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id);
        var options = new SchedulingGenerationOptions { MaxMatrixCandidates = SchedulingGenerationOptions.MinimumMaxMatrixCandidates };

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), options)
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id), new ItineraryStop(chosen.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(museum.Id, chosen.Id);
    }

    [Fact]
    public async Task CreateAdjustedVersion_PlaceOutsideTheSearchArea_IsAcceptedWhenItFits()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        // About 30 km north of the trip centre, outside the request's 10 km search radius.
        var faraway = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Far gallery", 16.3171m, 108.2068m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id), new ItineraryStop(faraway.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(museum.Id, faraway.Id);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_MandatoryPlaceOutsideTheSearchArea_IsKept()
    {
        await using var dbContext = TestDbContext.Create();
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum");
        var faraway = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Far gallery", 16.3171m, 108.2068m);
        // About 12 km away: inside the 10 km bounding box (so it is loaded), but outside the radius itself.
        var outsideOptional = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Outside radius", 16.1271m, 108.2868m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42, mandatoryPoiIdsJson: $"[{faraway.Id}]");
        var original = await AddItineraryAsync(dbContext, request, current.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Contain(faraway.Id).And.NotContain(outsideOptional.Id);
    }

    [Fact]
    public async Task CreateAdjustedVersion_InactivePlace_IsRejectedAsInactive()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var closed = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Closed gallery");
        dbContext.Entry(closed).Property(poi => poi.Status).CurrentValue = PointOfInterestStatus.Inactive;
        await dbContext.SaveChangesAsync();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id), new ItineraryStop(closed.Id)], CancellationToken.None);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.StopInfeasible);
        result.ErrorMetadata["reason"].Should().Be(StopInfeasibilityReasons.Inactive);
    }

    [Fact]
    public async Task CreateAdjustedVersion_PersistsTheTransportChosenForALeg()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Dragon Bridge", 16.0612m, 108.2277m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id, bridge.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, TransportMode.Walking), new ItineraryStop(bridge.Id)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var museumItem = result.Value.Items.Single(item => item.PointOfInterestId == museum.Id);
        museumItem.TransportModeToNext.Should().Be(TransportMode.Walking);
    }

    [Fact]
    public async Task CreateAdjustedVersion_AfterTheTravelerDropsAMandatoryPlace_Succeeds()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Dragon Bridge", 16.0612m, 108.2277m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42, mandatoryPoiIdsJson: $"[{museum.Id}]");
        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        request.KeepOnlyMandatoryPois([bridge.Id]);
        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(bridge.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        // Removing the museum frees time that a "New" place may fill; the museum itself never comes back.
        result.Value.Items
            .Where(item => item.Kind == ItineraryItemKind.Visit && !item.AddedByFill)
            .Select(item => item.PointOfInterestId!.Value)
            .Should().Equal(bridge.Id);
        VisitIds(result.Value).Should().NotContain(museum.Id);
        request.MandatoryPoiIdsJson.Should().Be("[]");
    }

    [Fact]
    public async Task CreateAdjustedVersion_PersistsMealCostAndDuration_WithoutAnExtraRest()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Museum", "Cham Museum", visitMinutes: 150);
        var restaurant = await AddPlanningReadyPoiAsync(dbContext, PoiCategoryNames.FoodAndDrink,
            "Bun Bo Ba Dung", visitMinutes: 45, hasShelter: true);
        restaurant.ConfigurePlanningMetadata(150_000m, "https://example.com/restaurant", Now);
        var request = await AddRequestAsync(dbContext, 42, restPreference: RestPreference.Auto);
        var original = await AddItineraryAsync(dbContext, request, museum.Id);
        var options = new SchedulingGenerationOptions { TransitionBufferMinutes = 5 };

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), options)
            .CreateAdjustedVersionAsync(original, request, [museum.Id, restaurant.Id], CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        await dbContext.SaveChangesAsync();
        dbContext.ChangeTracker.Clear();
        var saved = await dbContext.Itineraries.Include(itinerary => itinerary.Items)
            .SingleAsync(itinerary => itinerary.Id == result.Value.Id);
        saved.Items.Should().HaveCount(2);
        saved.Items.Should().NotContain(item => item.Kind == ItineraryItemKind.Rest);
        var meal = saved.Items.Single(item => item.PointOfInterestId == restaurant.Id);
        meal.Kind.Should().Be(ItineraryItemKind.Visit);
        meal.EstimatedCost.Should().Be(150_000m);
        (meal.PlannedDepartureUtc!.Value - meal.PlannedArrivalUtc!.Value).TotalMinutes.Should().Be(45);
    }

    [Fact]
    public async Task CreateAdjustedVersion_KeepsAFoodAndDrinkStopTheTravelerChose()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var restaurant = await AddPlanningReadyPoiAsync(dbContext, PoiCategoryNames.FoodAndDrink, "Mi Quang Ba Mua");
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(original, request, [museum.Id, restaurant.Id], CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.PointOfInterestId).Should().Contain(restaurant.Id);
    }

    [Fact]
    public async Task CreateAdjustedVersion_WhenStopsExceedEndTime_AutoExtendsAndSucceeds()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Dragon Bridge", 16.0612m, 108.2277m);
        var request = CreateRequest(42, Guid.NewGuid(), availableMinutes: 75);
        var generationOwnerId = Guid.NewGuid();
        request.ClaimGeneration(generationOwnerId, Now.AddMinutes(1), Now);
        request.CompleteGeneration(generationOwnerId, Now);
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();

        var original = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ValidToUtc.Should().BeAfter(request.StartAtUtc.AddMinutes(75));
    }

    // Zero buffers and 10-minute legs; the deadline is 240 minutes after the start.
    // Raw order: 120 + 90 + 60 + 4 legs = 310 minutes. Compressed once (<=25%): 90 + 68 + 45 + 40 = 243 minutes,
    // still 3 minutes late. Compressed twice it would be 194 minutes, which the policy does not allow.
    private static readonly SchedulingGenerationOptions NoBufferOptions =
        new() { TransitionBufferMinutes = 0, FinalReturnBufferMinutes = 0 };

    [Fact]
    public async Task Suggestions_Food_RestaurantNeedingAnExtension_ReportsExceedsEndTimeWithTripOverflow()
    {
        await using var dbContext = TestDbContext.Create();
        var (request, itinerary, _, _, restaurant) = await AddTightTripAsync(dbContext);
        var pagodaItemId = itinerary.Items.OrderBy(item => item.SequenceNo).Last().Id;

        var result = await CreateSuggestionsHandler(dbContext, options: NoBufferOptions).Handle(
            new GetItinerarySuggestionsQuery(itinerary.Id, request.TravelerUserId,
                GetItinerarySuggestionsQuery.KindFood, pagodaItemId, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var suggestion = result.Value.Items.Single(item => item.PoiId == restaurant.Id);
        suggestion.FitsItinerary.Should().BeFalse();
        suggestion.UnfitReason.Should().Be(StopInfeasibilityReasons.ExceedsEndTime);
        suggestion.OverflowMinutes.Should().Be(3);
    }

    [Fact]
    public async Task CreateAdjustedVersion_WhenCompressionIsNotEnough_ExtendsByExactlyTheOverflow()
    {
        await using var dbContext = TestDbContext.Create();
        var (request, itinerary, museum, pagoda, restaurant) = await AddTightTripAsync(dbContext);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(itinerary, request, [museum.Id, pagoda.Id, restaurant.Id], CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.ValidToUtc.Should().Be(request.StartAtUtc.AddMinutes(243));
        var minutes = result.Value.Items
            .Where(item => item.Kind == ItineraryItemKind.Visit)
            .ToDictionary(
                item => item.PointOfInterestId!.Value,
                item => (item.PlannedDepartureUtc!.Value - item.PlannedArrivalUtc!.Value).TotalMinutes);
        minutes[museum.Id].Should().Be(90);
        minutes[pagoda.Id].Should().Be(68);
        minutes[restaurant.Id].Should().Be(45);
    }

    [Fact]
    public async Task CreateAdjustedVersion_WhenNoExtensionWithinTheMaximumFits_IsRejected()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var island = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Far Island", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request, museum.Id);
        // Reaching the island and coming back takes 2 x 2200 minutes, beyond any trip length.
        var routing = new SlowLegProvider(island.Id, 2200);

        var result = await new ItineraryVersionService(dbContext, routing)
            .CreateAdjustedVersionAsync(original, request, [museum.Id, island.Id], CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ItineraryErrorCodes.StopInfeasible);
        dbContext.ChangeTracker.Entries<Itinerary>().Should().ContainSingle();
    }

    [Fact]
    public async Task CreateAdjustedVersion_WhenTheExtensionWouldPassSixteenHours_IsRejectedWithoutAnOffer()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var island = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Far Island", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request, museum.Id);
        // Reaching the island and coming back takes 2 x 500 minutes: a single day of 16 hours cannot hold it.
        var routing = new SlowLegProvider(island.Id, 500);
        var service = new ItineraryVersionService(dbContext, routing);

        var evaluation = await service.EvaluateStopVariantsAsync(
            request,
            [[new ItineraryStop(museum.Id), new ItineraryStop(island.Id)]],
            CancellationToken.None);
        var result = await service.CreateAdjustedVersionAsync(
            original, request, [museum.Id, island.Id], CancellationToken.None);

        evaluation.Value[0].Infeasibility!.Reason.Should().Be(StopInfeasibilityReasons.ExceedsEndTime);
        evaluation.Value[0].Infeasibility!.OverflowMinutes.Should().BeNull();
        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ItineraryErrorCodes.StopInfeasible);
        dbContext.ChangeTracker.Entries<Itinerary>().Should().ContainSingle();
    }

    private static async Task<(SchedulingRequest Request, Itinerary Itinerary, PointOfInterest Museum,
        PointOfInterest Pagoda, PointOfInterest Restaurant)> AddTightTripAsync(TestDbContext dbContext)
    {
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 120);
        var pagoda = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Linh Ung Pagoda",
            16.0475m, 108.2069m, visitMinutes: 90);
        var restaurant = await AddPlanningReadyPoiAsync(dbContext, PoiCategoryNames.FoodAndDrink, "Mi Quang Ba Mua",
            16.0480m, 108.2070m, visitMinutes: 60);
        var request = CreateRequest(42, Guid.NewGuid(), availableMinutes: 240);
        var generationOwnerId = Guid.NewGuid();
        request.ClaimGeneration(generationOwnerId, Now.AddMinutes(1), Now);
        request.CompleteGeneration(generationOwnerId, Now);
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();
        var itinerary = await AddItineraryAsync(dbContext, request, museum.Id, pagoda.Id);
        return (request, itinerary, museum, pagoda, restaurant);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_PlacesOutdoorStopsInTheMorningAndIndoorOnesAtNoon()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request);
        var museum = PointOfInterest.Create(
            PoiCategory.Create("Museum", null), "Cham Museum", 16.0471m, 108.2068m, 1, Now,
            indoorOutdoor: IndoorOutdoorType.Indoor, averageVisitDurationMinutes: 180, hasShelter: true);
        museum.ConfigurePlanningMetadata(60_000m, "https://example.com/museum", Now);
        museum.AddOpeningHour(PoiOpeningHour.Create(2, new TimeOnly(7, 0), new TimeOnly(20, 0), false));
        dbContext.PointsOfInterest.Add(museum);
        await dbContext.SaveChangesAsync();
        // Trip starts 09:00; legs are 10 min + 10 min buffer, so a 10-minute visit is centred at 09:25 (morning).
        var mountain = await AddPlanningReadyPoiAsync(dbContext, "Natural attraction", "Marble Mountains", visitMinutes: 10);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(mountain.Id, museum.Id);
        result.Value.Items.Single(item => item.PointOfInterestId == mountain.Id).RecommendationReason
            .Should().Be("Xếp vào buổi sáng khi trời mát, ít đông");
        result.Value.Items.Single(item => item.PointOfInterestId == museum.Id).RecommendationReason
            .Should().Be("Xếp vào buổi trưa để tránh nắng");
    }

    [Fact]
    public async Task CreateRegeneratedVersion_PersistsRoadDistanceAndTransportModeOfEachLeg()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request);
        _ = await AddPlanningReadyPoiAsync(dbContext, "Culture", "First stop");
        _ = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Second stop");

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        var items = result.Value.Items.OrderBy(item => item.SequenceNo).ToArray();
        items[0].TravelDistanceToNextMeters.Should().Be(4000);
        items[0].TransportModeToNext.Should().Be(request.TransportMode);
        items[^1].TravelDistanceToNextMeters.Should().BeNull();
        items[^1].TransportModeToNext.Should().BeNull();
    }

    [Fact]
    public async Task CreateAdjustedVersion_PersistsRoadDistanceAndTransportModeOfEachLeg()
    {
        await using var dbContext = TestDbContext.Create();
        var first = await AddPlanningReadyPoiAsync(dbContext, "Culture", "First stop");
        var second = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Second stop");
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var original = await AddItineraryAsync(dbContext, request);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(original, request, [first.Id, second.Id], CancellationToken.None);

        var items = result.Value.Items.OrderBy(item => item.SequenceNo).ToArray();
        items[0].TravelDistanceToNextMeters.Should().Be(4000);
        items[0].TransportModeToNext.Should().Be(request.TransportMode);
        items[^1].TravelDistanceToNextMeters.Should().BeNull();
    }

    [Fact]
    public async Task CreateAdjustedVersion_OptionalStopKeepsOptionalFlagAndWording()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Mandatory museum");
        var optionalPoi = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Optional museum");
        var request = await AddRequestAsync(
            dbContext,
            travelerUserId: 42,
            mandatoryPoiIdsJson: $"[{mandatoryPoi.Id}]");
        var original = await AddItineraryAsync(dbContext, request);

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(
                original,
                request,
                [mandatoryPoi.Id, optionalPoi.Id],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var mandatoryItem = result.Value.Items.Single(item => item.PointOfInterestId == mandatoryPoi.Id);
        mandatoryItem.IsMandatory.Should().BeTrue();
        mandatoryItem.RecommendationReason.Should().Be("Điểm bạn đã chọn");
        var optionalItem = result.Value.Items.Single(item => item.PointOfInterestId == optionalPoi.Id);
        optionalItem.IsMandatory.Should().BeFalse();
        optionalItem.RecommendationReason.Should().NotBe("Điểm bạn đã chọn");
        optionalItem.RecommendationReason.Should().Be("Vừa thời gian chuyến đi");
    }

    [Fact]
    public async Task CreateRegeneratedVersion_LimitsRouteMatrixToConfiguredCandidateCap()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, 42);
        var original = await AddItineraryAsync(dbContext, request);
        for (var index = 0; index < 45; index++)
        {
            _ = await AddPlanningReadyPoiAsync(dbContext, "Culture", $"POI {index:00}");
        }

        var provider = new RecordingRouteDurationProvider();
        var result = await new ItineraryVersionService(dbContext, provider)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        provider.LastPointCount.Should().Be(SchedulingGenerationOptions.DefaultMaxMatrixCandidates + 2);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_MandatoryCandidateSurvivesRouteMatrixCap()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await AddPlanningReadyPoiAsync(
            dbContext,
            "Culture",
            "Mandatory boundary POI",
            latitude: 16.05m,
            longitude: 108.21m);
        var request = await AddRequestAsync(dbContext, 42, $"[{mandatoryPoi.Id}]");
        var original = await AddItineraryAsync(dbContext, request);
        for (var index = 0; index < 45; index++)
        {
            _ = await AddPlanningReadyPoiAsync(dbContext, "Culture", $"Optional POI {index:00}");
        }

        var provider = new RecordingRouteDurationProvider();
        var result = await new ItineraryVersionService(dbContext, provider)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        provider.LastPointCount.Should().Be(SchedulingGenerationOptions.DefaultMaxMatrixCandidates + 2);
        provider.LastPoints.Should().Contain(new RoutePoint(mandatoryPoi.Latitude, mandatoryPoi.Longitude, mandatoryPoi.Id));
    }

    [Fact]
    public async Task CreateRegeneratedVersion_WhenPublicTransitIsStored_ReturnsControlledInfeasibleResult()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, 42, transportMode: TransportMode.PublicTransit);
        var original = await AddItineraryAsync(dbContext, request);
        _ = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Museum");
        var provider = new RecordingRouteDurationProvider();

        var result = await new ItineraryVersionService(dbContext, provider)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ItineraryErrorCodes.ConstraintsInfeasible);
        provider.LastPointCount.Should().BeNull();
    }

    [Fact]
    public async Task CreateAdjustedVersion_WhenPublicTransitIsStored_ReturnsControlledInfeasibleResult()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, 42, transportMode: TransportMode.PublicTransit);
        var original = await AddItineraryAsync(dbContext, request);
        var provider = new RecordingRouteDurationProvider();

        var result = await new ItineraryVersionService(dbContext, provider)
            .CreateAdjustedVersionAsync(original, request, Array.Empty<long>(), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ItineraryErrorCodes.ConstraintsInfeasible);
        provider.LastPointCount.Should().BeNull();
    }

    [Fact]
    public async Task CreateAdjustedVersion_DistantPoiOutsideBoundingBox_IsLoadedAndScheduled()
    {
        await using var dbContext = TestDbContext.Create();
        var mandatoryPoi = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Mandatory museum");
        var distantPoi = await AddPlanningReadyPoiAsync(
            dbContext,
            "Culture",
            "Distant Hanoi museum",
            latitude: 21.0285m,
            longitude: 105.8542m);
        var request = await AddRequestAsync(
            dbContext,
            42,
            mandatoryPoiIdsJson: $"[{mandatoryPoi.Id}]");
        var original = await AddItineraryAsync(dbContext, request);

        var result = await new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(
                original,
                request,
                [mandatoryPoi.Id, distantPoi.Id],
                CancellationToken.None);

        // The stub routing reaches every point in minutes, so only the distance filter could reject it.
        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(mandatoryPoi.Id, distantPoi.Id);
    }

    // UC-10 item 6 (spec .scratch/uc10-behavior-learning §3.5, D4): regenerate ranks like create.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateRegeneratedVersion_WithTheRankingOrchestrator_PicksThePlaceTheAiRanksHigher(
        bool aiPrefersTheSecondPark)
    {
        // Only one five-hour visit fits. Both parks score the same by the rules, so the AI decides.
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var request = await AddRequestAsync(dbContext, travelerUserId);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum", visitMinutes: 300);
        var firstPark = await AddPlanningReadyPoiAsync(dbContext, "Nature", "First park", visitMinutes: 300);
        var secondPark = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Second park", visitMinutes: 300);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(travelerUserId, "[\"culture\"]", Now));
        var original = await AddItineraryAsync(dbContext, request, current.Id);
        var preferred = aiPrefersTheSecondPark ? secondPark : firstPark;
        var provider = new StubRankingProvider(poiId => poiId == preferred.Id ? 0.9m : 0.1m);

        var result = await ServiceWithRanking(dbContext, provider)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(preferred.Id);
        provider.LastRequest!.Context.PreferenceTokens.Should().Equal("culture");
    }

    [Fact]
    public async Task CreateRegeneratedVersion_WithTheRankingOrchestrator_SendsWhatTheTravelerRemoved()
    {
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var request = await AddRequestAsync(dbContext, travelerUserId);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum", visitMinutes: 300);
        var removed = await AddPlanningReadyPoiAsync(dbContext, "Temple", "Removed pagoda", visitMinutes: 300);
        _ = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other park", visitMinutes: 300);
        var original = await AddItineraryAsync(dbContext, request, current.Id);
        dbContext.RecommendationBehaviorEvents.Add(RecommendationBehaviorEvent.Create(
            travelerUserId, removed.Id, original.Id, RecommendationEventType.Dislike, null, null, false,
            RecommendationCaptureSource.ItineraryEdit, Now, Guid.NewGuid()));
        await dbContext.SaveChangesAsync();
        var provider = new StubRankingProvider(_ => 0.5m);

        var result = await ServiceWithRanking(dbContext, provider)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        // No declared interests: the behavior profile alone is enough to consult the AI.
        provider.LastRequest!.Context.PreferenceTokens.Should().BeEmpty();
        provider.LastRequest.Context.Behavior!.Disliked.Should().ContainSingle()
            .Which.PoiId.Should().Be(removed.Id);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_WithTheRankingOrchestrator_KeepsMandatoryPlacesAndNeverRanksThem()
    {
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var mandatory = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Mandatory museum", visitMinutes: 120);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Current park", visitMinutes: 120);
        var other = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other park", visitMinutes: 120);
        var request = await AddRequestAsync(dbContext, travelerUserId, $"[{mandatory.Id}]");
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(travelerUserId, "[\"nature\"]", Now));
        var original = await AddItineraryAsync(dbContext, request, mandatory.Id, current.Id);
        var provider = new StubRankingProvider(_ => 0.5m);

        var result = await ServiceWithRanking(dbContext, provider)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Contain([mandatory.Id, other.Id]);
        provider.LastRequest!.Candidates.Select(candidate => candidate.PoiId).Should().NotContain(mandatory.Id);
    }

    [Fact]
    public async Task CreateRegeneratedVersion_WithTheRankingProviderDisabled_StillSuggestsAnotherPlace()
    {
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var request = await AddRequestAsync(dbContext, travelerUserId);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum", visitMinutes: 300);
        var other = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other park", visitMinutes: 300);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(travelerUserId, "[\"culture\"]", Now));
        var original = await AddItineraryAsync(dbContext, request, current.Id);
        var provider = new StubRankingProvider(_ => 0.5m);

        var result = await ServiceWithRanking(dbContext, provider, providerEnabled: false)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(other.Id);
        provider.LastRequest.Should().BeNull();
    }

    [Fact]
    public async Task CreateRegeneratedVersion_DoesNotSuggestAStopTheTravelerRemovedRecently()
    {
        // Decision D8: the pagoda scores best by the rules, but the traveler removed it three days ago.
        await using var dbContext = TestDbContext.Create();
        const long travelerUserId = 42;
        var request = await AddRequestAsync(dbContext, travelerUserId);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Current park", visitMinutes: 300);
        var removed = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Removed pagoda", visitMinutes: 300);
        var other = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other park", visitMinutes: 300);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(travelerUserId, "[\"culture\"]", Now));
        var original = await AddItineraryAsync(dbContext, request, current.Id);
        dbContext.RecommendationBehaviorEvents.Add(RecommendationBehaviorEvent.Create(
            travelerUserId, removed.Id, original.Id, RecommendationEventType.Dislike, null, null, false,
            RecommendationCaptureSource.ItineraryEdit, Now.AddDays(-3), Guid.NewGuid()));
        await dbContext.SaveChangesAsync();

        var result = await ServiceWithRanking(dbContext, new StubRankingProvider(_ => 0.5m), providerEnabled: false)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        VisitIds(result.Value).Should().Equal(other.Id);
    }

    private static ItineraryVersionService ServiceWithRanking(
        TestDbContext dbContext,
        IPoiRankingProvider provider,
        bool providerEnabled = true)
    {
        var rankingOptions = new PersonalizationRankingOptions();
        return new ItineraryVersionService(
            dbContext,
            new FixedRouteDurationProvider(),
            poiRankingOrchestrator: new PoiRankingOrchestrator(
                new PersonalBehaviorFeatureAggregator(dbContext),
                provider,
                rankingOptions,
                providerEnabled,
                NullLogger<PoiRankingOrchestrator>.Instance,
                new BehaviorProfileBuilder(dbContext, new FakeDateTimeProvider { UtcNow = Now }, rankingOptions)));
    }

    private sealed class StubRankingProvider(Func<long, decimal> score) : IPoiRankingProvider
    {
        public PoiRankingRequest? LastRequest { get; private set; }

        public Task<Result<PoiRankingResult>> RankAsync(PoiRankingRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(Result.Success(new PoiRankingResult(
                request.Candidates
                    .Select(candidate => new PoiRankingItem(candidate.PoiId, score(candidate.PoiId), null))
                    .ToArray())));
        }
    }

    private static async Task<SchedulingRequest> AddRequestAfterTwoUnrelatedRequestsAsync(TestDbContext dbContext)
    {
        dbContext.SchedulingRequests.AddRange(
            CreateRequest(40, Guid.NewGuid()),
            CreateRequest(41, Guid.NewGuid()));
        await dbContext.SaveChangesAsync();
        return await AddRequestAsync(dbContext, 42);
    }

    private static async Task<SchedulingRequest> AddRequestAsync(
        TestDbContext dbContext,
        long travelerUserId,
        string mandatoryPoiIdsJson = "[]",
        TransportMode transportMode = TransportMode.Motorbike,
        RestPreference restPreference = RestPreference.None,
        bool allowShorterVisits = false,
        bool lunchBreak = false)
    {
        var request = CreateRequest(
            travelerUserId,
            Guid.NewGuid(),
            mandatoryPoiIdsJson,
            transportMode,
            restPreference: restPreference,
            allowShorterVisits: allowShorterVisits,
            lunchBreak: lunchBreak);
        var generationOwnerId = Guid.NewGuid();
        request.ClaimGeneration(generationOwnerId, Now.AddMinutes(1), Now);
        request.CompleteGeneration(generationOwnerId, Now);
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();
        return request;
    }

    private static SchedulingRequest CreateRequest(
        long travelerUserId,
        Guid idempotencyKey,
        string mandatoryPoiIdsJson = "[]",
        TransportMode transportMode = TransportMode.Motorbike,
        int availableMinutes = 480,
        RestPreference restPreference = RestPreference.None,
        bool allowShorterVisits = false,
        bool lunchBreak = false) =>
        SchedulingRequest.Create(
            travelerUserId,
            idempotencyKey,
            new string('a', SchedulingRequest.RequestHashLength),
            Now.AddHours(1),
            "Asia/Ho_Chi_Minh",
            16.0471m,
            108.2068m,
            16.0471m,
            108.2068m,
            null,
            true,
            availableMinutes,
            transportMode,
            10m,
            800_000m,
            mandatoryPoiIdsJson,
            restPreference,
            Now,
            allowShorterVisits: allowShorterVisits,
            lunchBreak: lunchBreak);

    private static long[] VisitIds(Itinerary itinerary) => itinerary.Items
        .Where(item => item.Kind == ItineraryItemKind.Visit)
        .OrderBy(item => item.SequenceNo)
        .Select(item => item.PointOfInterestId!.Value)
        .ToArray();

    [Fact]
    public async Task Suggestions_Food_ListsRestaurantsThatFitFirstAndGreysOutClosedOnes()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var openRestaurant = await AddPlanningReadyPoiAsync(dbContext, "Cafe", "Mi Quang Ba Mua", 16.0480m, 108.2070m);
        openRestaurant.LinkTripadvisorLocation(8_064_453);
        var breakfastOnly = PointOfInterest.Create(
            PoiCategory.Create(PoiCategoryNames.FoodAndDrink, null), "Breakfast stall", 16.0472m, 108.2069m, 1, Now,
            averageVisitDurationMinutes: 45);
        breakfastOnly.ConfigurePlanningMetadata(30_000m, "https://example.com/breakfast", Now);
        breakfastOnly.AddOpeningHour(PoiOpeningHour.Create(2, new TimeOnly(6, 0), new TimeOnly(9, 30), false));
        dbContext.PointsOfInterest.Add(breakfastOnly);
        await dbContext.SaveChangesAsync();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id);
        var museumItemId = itinerary.Items.Single().Id;

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(itinerary.Id, 42, GetItinerarySuggestionsQuery.KindFood, museumItemId, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.PoiId).Should().Equal(openRestaurant.Id, breakfastOnly.Id);
        var fits = result.Value.Items[0];
        fits.FitsItinerary.Should().BeTrue();
        fits.CostKind.Should().Be(CostKind.AverageSpend);
        fits.DistanceSource.Should().Be(SuggestionDistanceSources.Road);
        fits.DistanceFromPreviousMeters.Should().Be(4000);
        fits.DetourMinutes.Should().BePositive();
        fits.Tripadvisor!.Rating.Should().Be(3.7m);
        var closed = result.Value.Items[1];
        closed.FitsItinerary.Should().BeFalse();
        closed.OpenAtArrival.Should().BeFalse();
        closed.UnfitReason.Should().Be(StopInfeasibilityReasons.ClosedAtArrival);
        closed.ClosesAt.Should().Be("09:30");
    }

    [Fact]
    public async Task Suggestions_Replace_OffersOnlyPlacesOfTheSameCategory()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var gallery = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Fine Arts Museum", 16.0480m, 108.2070m);
        _ = await AddPlanningReadyPoiAsync(dbContext, "Cafe", "Mi Quang Ba Mua", 16.0481m, 108.2071m);
        _ = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Son Tra", 16.0482m, 108.2072m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(
                itinerary.Id, 42, GetItinerarySuggestionsQuery.KindReplace, null, itinerary.Items.Single().Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.PoiId).Should().Equal(gallery.Id);
        result.Value.Items[0].CostKind.Should().Be(CostKind.AdmissionTicket);
    }

    [Fact]
    public async Task Suggestions_Replace_WhenSameCategoryExhausted_OffersOtherAttractionsInRadius()
    {
        await using var dbContext = TestDbContext.Create();
        var natureStop = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Apec Park");
        _ = await AddPlanningReadyPoiAsync(dbContext, PoiCategoryNames.FoodAndDrink, "Mi Quang Ba Mua", 16.0481m, 108.2071m);
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Museum", "Cham Museum", 16.0482m, 108.2072m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, natureStop.Id);

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(
                itinerary.Id, 42, GetItinerarySuggestionsQuery.KindReplace, null, itinerary.Items.Single().Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.PoiId).Should().Equal(museum.Id);
    }

    [Fact]
    public async Task Suggestions_ReplaceIndoorOnly_OffersOnlyReviewedIndoorAttractionsOfAnyCategory()
    {
        await using var dbContext = TestDbContext.Create();
        var beach = await AddPlanningReadyPoiAsync(dbContext, "Nature", "My Khe Beach");
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Museum", "Cham Museum", 16.0480m, 108.2070m);
        var unreviewedIndoor = await AddPlanningReadyPoiAsync(dbContext, "Museum", "Unreviewed Gallery", 16.0481m, 108.2071m);
        var outdoorPark = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Apec Park", 16.0482m, 108.2072m);
        var indoorCafe = await AddPlanningReadyPoiAsync(dbContext, PoiCategoryNames.FoodAndDrink, "Indoor Cafe", 16.0483m, 108.2073m);
        museum.ReviewIndoorOutdoor(IndoorOutdoorType.Indoor, Now);
        outdoorPark.ReviewIndoorOutdoor(IndoorOutdoorType.Outdoor, Now);
        indoorCafe.ReviewIndoorOutdoor(IndoorOutdoorType.Indoor, Now);
        dbContext.Entry(unreviewedIndoor).Property(poi => poi.IndoorOutdoor).CurrentValue = IndoorOutdoorType.Indoor;
        await dbContext.SaveChangesAsync();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, beach.Id);

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(
                itinerary.Id, 42, GetItinerarySuggestionsQuery.KindReplace, null, itinerary.Items.Single().Id,
                IndoorOnly: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.PoiId).Should().Equal(museum.Id);
    }

    [Fact]
    public async Task Suggestions_ReplaceIndoorOnly_WhenNoReviewedIndoorPlace_OffersNothing()
    {
        await using var dbContext = TestDbContext.Create();
        var beach = await AddPlanningReadyPoiAsync(dbContext, "Nature", "My Khe Beach");
        var park = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Apec Park", 16.0480m, 108.2070m);
        park.ReviewIndoorOutdoor(IndoorOutdoorType.Mixed, Now);
        await dbContext.SaveChangesAsync();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, beach.Id);

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(
                itinerary.Id, 42, GetItinerarySuggestionsQuery.KindReplace, null, itinerary.Items.Single().Id,
                IndoorOnly: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Suggestions_ByAnotherTraveler_AreDenied()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(itinerary.Id, 99, GetItinerarySuggestionsQuery.KindFood, itinerary.Items.Single().Id, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Suggestions_ReplaceAMandatoryStop_OffersPlacesThatFit()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var gallery = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Fine Arts Museum", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42, mandatoryPoiIdsJson: $"[{museum.Id}]");
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(
                itinerary.Id, 42, GetItinerarySuggestionsQuery.KindReplace, null, itinerary.Items.Single().Id),
            CancellationToken.None);

        result.Value.Items.Should().ContainSingle(item => item.PoiId == gallery.Id)
            .Which.FitsItinerary.Should().BeTrue();
    }

    [Fact]
    public async Task Suggestions_WhenTheSuggestionMakesALaterStopMissItsClosingTime_NamesThatStop()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = PointOfInterest.Create(
            PoiCategory.Create("Culture", null), "Morning market", 16.0473m, 108.2069m, 1, Now,
            averageVisitDurationMinutes: 30);
        bridge.ConfigurePlanningMetadata(0m, "https://example.com/market", Now);
        bridge.AddOpeningHour(PoiOpeningHour.Create(2, new TimeOnly(7, 0), new TimeOnly(11, 15), false));
        dbContext.PointsOfInterest.Add(bridge);
        var restaurant = await AddPlanningReadyPoiAsync(dbContext, PoiCategoryNames.FoodAndDrink, "Mi Quang Ba Mua", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id, bridge.Id);
        var museumItemId = itinerary.Items.Single(item => item.PointOfInterestId == museum.Id).Id;

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(itinerary.Id, 42, GetItinerarySuggestionsQuery.KindFood, museumItemId, null),
            CancellationToken.None);

        var suggestion = result.Value.Items.Single(item => item.PoiId == restaurant.Id);
        suggestion.FitsItinerary.Should().BeFalse();
        suggestion.OpenAtArrival.Should().BeTrue();
        suggestion.UnfitReason.Should().Be(StopInfeasibilityReasons.ClosedAtArrival);
        suggestion.UnfitPoiId.Should().Be(bridge.Id);
        suggestion.ClosesAt.Should().Be("20:00");
    }

    [Fact]
    public async Task Suggestions_Food_WhenTheItineraryIsFull_OffersNothingThatCouldNotBeSaved()
    {
        await using var dbContext = TestDbContext.Create();
        var stops = new List<long>();
        for (var index = 0; index < AdjustItineraryItemsCommand.MaxStops; index++)
        {
            stops.Add((await AddPlanningReadyPoiAsync(dbContext, "Culture", $"Stop {index}", 16.0471m + (index / 10_000m), 108.2068m)).Id);
        }

        _ = await AddPlanningReadyPoiAsync(dbContext, PoiCategoryNames.FoodAndDrink, "Mi Quang Ba Mua", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, [.. stops]);

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(
                itinerary.Id, 42, GetItinerarySuggestionsQuery.KindFood, itinerary.Items.First().Id, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Suggestions_ForAGroupMemberWhoCannotEdit_AreDenied()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id);
        var group = TravelGroup.Create(itinerary.Id, 42, "Family trip", Now);
        group.AddMember(GroupMember.CreateHost(group, 42, Now));
        group.AddMember(GroupMember.CreateMember(group, 77, Now));
        dbContext.TravelGroups.Add(group);
        await dbContext.SaveChangesAsync();

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(itinerary.Id, 77, GetItinerarySuggestionsQuery.KindFood, itinerary.Items.Single().Id, null),
            CancellationToken.None);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.OwnerPermissionRequired);
    }

    [Fact]
    public async Task ItineraryAccess_WhenClosedRowRetainsActiveMember_DoesNotGrantGroupAccess()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id);
        var group = TravelGroup.Create(itinerary.Id, 42, "Closed family trip", Now);
        var host = GroupMember.CreateHost(group, 42, Now);
        var member = GroupMember.CreateMember(group, 77, Now);
        group.AddMember(host);
        group.AddMember(member);
        dbContext.TravelGroups.Add(group);
        await dbContext.SaveChangesAsync();

        typeof(TravelGroup).GetProperty(nameof(TravelGroup.Status))!
            .SetValue(group, TravelGroupStatus.Closed);
        typeof(TravelGroup).GetProperty(nameof(TravelGroup.ClosedAtUtc))!
            .SetValue(group, Now);
        await dbContext.SaveChangesAsync();

        var access = await new ItineraryAccessService(dbContext).ResolveCurrentAsync(
            itinerary.Id, 77, trackCurrent: false, CancellationToken.None);

        access.IsFailure.Should().BeTrue();
        access.ErrorCode.Should().Be(ItineraryErrorCodes.AccessDenied);
    }

    [Fact]
    public async Task ListItineraries_WhenGroupCloses_HidesPlanFromNonOwner()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id);
        var group = TravelGroup.Create(itinerary.Id, 42, "Closed family trip", Now);
        group.AddMember(GroupMember.CreateHost(group, 42, Now));
        group.AddMember(GroupMember.CreateMember(group, 77, Now));
        dbContext.TravelGroups.Add(group);
        await dbContext.SaveChangesAsync();
        typeof(TravelGroup).GetProperty(nameof(TravelGroup.Status))!
            .SetValue(group, TravelGroupStatus.Closed);
        typeof(TravelGroup).GetProperty(nameof(TravelGroup.ClosedAtUtc))!
            .SetValue(group, Now);
        await dbContext.SaveChangesAsync();

        var handler = new ListMyItinerariesQueryHandler(dbContext, new FakeDateTimeProvider { UtcNow = Now });
        var memberResult = await handler.Handle(new ListMyItinerariesQuery(77, 1, 20), CancellationToken.None);
        var ownerResult = await handler.Handle(new ListMyItinerariesQuery(42, 1, 20), CancellationToken.None);

        memberResult.Value.Items.Should().BeEmpty();
        ownerResult.Value.Items.Should().ContainSingle(item => item.ItineraryId == itinerary.Id);
    }

    [Fact]
    public async Task Suggestions_Food_SayWhetherTripadvisorHasRecentReviewsToShow()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var reviewed = await AddPlanningReadyPoiAsync(dbContext, PoiCategoryNames.FoodAndDrink, "Banh Xeo Ba Duong", 16.0480m, 108.2070m);
        reviewed.LinkTripadvisorLocation(6_961_132);
        var quiet = await AddPlanningReadyPoiAsync(dbContext, PoiCategoryNames.FoodAndDrink, "My Quang Que Xua", 16.0481m, 108.2071m);
        quiet.LinkTripadvisorLocation(9_739_777);
        await dbContext.SaveChangesAsync();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        var result = await CreateSuggestionsHandler(dbContext, locationsWithReviews: [6_961_132]).Handle(
            new GetItinerarySuggestionsQuery(itinerary.Id, 42, GetItinerarySuggestionsQuery.KindFood, itinerary.Items.Single().Id, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Single(item => item.PoiId == reviewed.Id).Tripadvisor!.HasRecentReviews.Should().BeTrue();
        result.Value.Items.Single(item => item.PoiId == quiet.Id).Tripadvisor!.HasRecentReviews.Should().BeFalse();
    }

    [Fact]
    public async Task CreateRegeneratedVersion_RecordsBoundaryLegsOnSuccessor()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var current = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Current museum", visitMinutes: 300);
        var other = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Other park", visitMinutes: 300);
        var original = await AddItineraryAsync(dbContext, request, current.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.InitialTravelDurationMinutes.Should().Be(10);
        result.Value.InitialTravelDistanceMeters.Should().Be(4000);
        result.Value.ReturnTravelDurationMinutes.Should().Be(10);
        result.Value.ReturnTravelDistanceMeters.Should().Be(4000);
    }

    [Fact]
    public async Task CreateAdjustedVersion_RecordsRecomputedBoundaryLegsOnSuccessor()
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var stop1 = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Stop 1", 16.0480m, 108.2070m);
        var stop2 = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Stop 2", 16.0500m, 108.2090m);
        var original = await AddItineraryAsync(dbContext, request, stop1.Id, stop2.Id);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider())
            .CreateAdjustedVersionAsync(original, request, [stop2.Id, stop1.Id], CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.InitialTravelDurationMinutes.Should().Be(10);
        result.Value.InitialTravelDistanceMeters.Should().Be(4000);
        result.Value.ReturnTravelDurationMinutes.Should().Be(10);
        result.Value.ReturnTravelDistanceMeters.Should().Be(4000);
    }

    [Theory]
    [InlineData("reorder", 7, 3)]
    [InlineData("remove-first", 7, 7)]
    [InlineData("replace-first", 5, 7)]
    public async Task CreateAdjustedVersion_RecomputesBoundaryLegsFromTheNewFirstAndLastStop(
        string change,
        int expectedInitialMinutes,
        int expectedReturnMinutes)
    {
        await using var dbContext = TestDbContext.Create();
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var stop1 = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Stop 1", 16.0480m, 108.2070m);
        var stop2 = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Stop 2", 16.0500m, 108.2090m);
        var stop3 = await AddPlanningReadyPoiAsync(dbContext, "Nature", "Stop 3", 16.0510m, 108.2100m);
        var original = await AddItineraryAsync(dbContext, request, stop1.Id, stop2.Id);
        // Keeps the freed time of a removal unfilled, so that only the boundary legs are compared.
        request.DismissFillPois([stop3.Id]);
        // Stale values prove the successor is recomputed, not copied from the source.
        original.RecordBoundaryLegs(99, 99_000, 99, 99_000);
        await dbContext.SaveChangesAsync();
        // Boundary leg minutes = the weight of the stop it touches (stop1 = 3, stop2 = 7, stop3 = 5).
        var provider = new PerStopLegProvider(new Dictionary<long, int>
        {
            [stop1.Id] = 3,
            [stop2.Id] = 7,
            [stop3.Id] = 5,
        });
        long[] order = change switch
        {
            "reorder" => [stop2.Id, stop1.Id],
            "remove-first" => [stop2.Id],
            _ => [stop3.Id, stop2.Id],
        };

        var result = await new ItineraryVersionService(dbContext, provider)
            .CreateAdjustedVersionAsync(original, request, order, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.InitialTravelDurationMinutes.Should().Be(expectedInitialMinutes);
        result.Value.InitialTravelDistanceMeters.Should().Be(expectedInitialMinutes * 1000);
        result.Value.ReturnTravelDurationMinutes.Should().Be(expectedReturnMinutes);
        result.Value.ReturnTravelDistanceMeters.Should().Be(expectedReturnMinutes * 1000);
    }

    [Fact]
    public async Task Suggestions_ReplaceFirstStop_UsesRoadDistanceFromInitialLeg()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Cham Museum");
        var gallery = await AddPlanningReadyPoiAsync(dbContext, "Culture", "Fine Arts Museum", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, travelerUserId: 42);
        var itinerary = await AddItineraryAsync(dbContext, request, 1, museum.Id);

        var result = await CreateSuggestionsHandler(dbContext).Handle(
            new GetItinerarySuggestionsQuery(
                itinerary.Id, 42, GetItinerarySuggestionsQuery.KindReplace, null, itinerary.Items.Single().Id),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var suggestion = result.Value.Items.Single(item => item.PoiId == gallery.Id);
        suggestion.DistanceSource.Should().Be(SuggestionDistanceSources.Road);
        suggestion.DistanceFromPreviousMeters.Should().Be(4000);
    }

    private static GetItinerarySuggestionsQueryHandler CreateSuggestionsHandler(
        TestDbContext dbContext,
        IReadOnlyCollection<long>? locationsWithReviews = null,
        SchedulingGenerationOptions? options = null) =>
        new(
            dbContext,
            new ItineraryAccessService(dbContext),
            new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), options),
            new FakeTripadvisorClient(locationsWithReviews ?? []));

    private sealed class FakeTripadvisorClient(IReadOnlyCollection<long> locationsWithReviews) : ITripadvisorClient
    {
        public bool IsEnabled => true;

        public Task<IReadOnlyDictionary<long, TripadvisorRating>> GetRatingsAsync(
            IReadOnlyCollection<long> locationIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<long, TripadvisorRating>>(locationIds.ToDictionary(
                id => id,
                id => new TripadvisorRating(id, 3.7m, 97, "https://ta/3.5.png", "https://ta/" + id)));

        public Task<IReadOnlyList<ExternalReviewDto>> GetReviewsAsync(
            long locationId,
            int size,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalReviewDto>>(locationsWithReviews.Contains(locationId)
                ? [new ExternalReviewDto(1, 5, "Great", "Crispy pancakes", "en", null, null, "traveler", null, null)]
                : []);
    }

    private static Task<Itinerary> AddItineraryAsync(
        TestDbContext dbContext,
        SchedulingRequest request,
        params long[] visitPoiIds) =>
        AddItineraryAsync(dbContext, request, version: 1, visitPoiIds);

    private static async Task<Itinerary> AddItineraryAsync(
        TestDbContext dbContext,
        SchedulingRequest request,
        int version,
        params long[] visitPoiIds)
    {
        var itinerary = Itinerary.CreateCspGenerated(
            request,
            "Generated trip",
            Now.AddHours(1),
            Now.AddHours(5),
            version);
        for (var index = 0; index < visitPoiIds.Length; index++)
        {
            itinerary.AddItem(ItineraryItem.CreateVisit(
                index + 1,
                visitPoiIds[index],
                Now.AddHours(1 + index),
                Now.AddHours(2 + index),
                false,
                60_000m,
                "Suggested nearby location"));
        }

        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();
        return itinerary;
    }

    private static async Task<PointOfInterest> AddPlanningReadyPoiAsync(
        TestDbContext dbContext,
        string categoryName,
        string poiName,
        decimal latitude = 16.0471m,
        decimal longitude = 108.2068m,
        int visitMinutes = 60,
        bool hasShelter = false)
    {
        var poi = PointOfInterest.Create(
            PoiCategory.Create(categoryName, null),
            poiName,
            latitude,
            longitude,
            1,
            Now,
            averageVisitDurationMinutes: visitMinutes,
            hasShelter: hasShelter);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/poi", Now);
        poi.AddOpeningHour(PoiOpeningHour.Create(
            2,
            new TimeOnly(7, 0),
            new TimeOnly(20, 0),
            false));
        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        return poi;
    }

    private sealed class RecordingItineraryMutationLock : IItineraryMutationLock
    {
        public List<long> AcquiredResources { get; } = [];

        public Task AcquireAsync(long itineraryId, CancellationToken cancellationToken)
        {
            AcquiredResources.Add(itineraryId);
            return Task.CompletedTask;
        }

        public Task AcquireTripAsync(long tripId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FixedRouteDurationProvider : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            var durations = new int[points.Count, points.Count];
            var meters = new int[points.Count, points.Count];
            for (var row = 0; row < points.Count; row++)
            {
                for (var column = 0; column < points.Count; column++)
                {
                    durations[row, column] = row == column ? 0 : 10;
                    meters[row, column] = row == column ? 0 : 4000;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations, unreachable: null, meters: meters));
        }
    }

    /// <summary>Leg minutes = weight(from) + weight(to); the start and end points weigh 0.</summary>
    private sealed class PerStopLegProvider(IReadOnlyDictionary<long, int> weights) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            int Weight(RoutePoint point) =>
                point.PoiId is { } id && weights.TryGetValue(id, out var weight) ? weight : 0;

            var durations = new int[points.Count, points.Count];
            var meters = new int[points.Count, points.Count];
            for (var row = 0; row < points.Count; row++)
            {
                for (var column = 0; column < points.Count; column++)
                {
                    var minutes = row == column ? 0 : Weight(points[row]) + Weight(points[column]);
                    durations[row, column] = minutes;
                    meters[row, column] = minutes * 1000;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations, unreachable: null, meters: meters));
        }
    }

    private sealed class SlowLegProvider(long slowPoiId, int slowMinutes) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            var durations = new int[points.Count, points.Count];
            for (var row = 0; row < points.Count; row++)
            {
                for (var column = 0; column < points.Count; column++)
                {
                    var slow = points[row].PoiId == slowPoiId || points[column].PoiId == slowPoiId;
                    durations[row, column] = row == column ? 0 : slow ? slowMinutes : 10;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations));
        }
    }

    private sealed class RecordingRouteDurationProvider : IRouteDurationProvider
    {
        public int? LastPointCount { get; private set; }
        public IReadOnlyList<RoutePoint>? LastPoints { get; private set; }

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            LastPointCount = points.Count;
            LastPoints = points.ToArray();
            var durations = new int[points.Count, points.Count];
            return Task.FromResult(RouteDurationMatrix.Create(durations));
        }
    }
}