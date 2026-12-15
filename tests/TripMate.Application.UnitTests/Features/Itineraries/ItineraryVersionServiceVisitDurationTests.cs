using FluentAssertions;

using Microsoft.Extensions.Options;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

/// <summary>
/// UC-10 phase 2 (A2): the pace scales the visit minutes of optional places when a version is regenerated, adjusted,
/// evaluated for suggestions and rerouting, and when spare time is filled. Mandatory places keep the catalog duration.
/// </summary>
public sealed class ItineraryVersionServiceVisitDurationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);

    private static readonly SchedulingGenerationOptions NoBufferOptions =
        new() { TransitionBufferMinutes = 0, FinalReturnBufferMinutes = 0 };

    private const decimal StartLatitude = 16.0471m;
    private const decimal StartLongitude = 108.2068m;

    private static WeightedRequestInputsFactory RelaxedFactor(double relaxed = 1.2) =>
        new(new PersonalParamsFactory(Options.Create(new PersonalizationOptions
        {
            VisitDurationFactor = new Dictionary<TravelerPace, double>
            {
                [TravelerPace.Relaxed] = relaxed,
                [TravelerPace.Moderate] = 1.0,
                [TravelerPace.Fast] = 1.0,
            },
        })));

    private static ItineraryVersionService Service(TestDbContext dbContext, double relaxed = 1.2) =>
        new(dbContext, new FixedRouteDurationProvider(), NoBufferOptions, weightedInputsFactory: RelaxedFactor(relaxed));

    private static async Task SaveProfileAsync(TestDbContext dbContext, TravelerPace? pace)
    {
        var profile = TravelerProfile.CreateEmpty(42, Now);
        profile.ReplacePreferences(null, null, pace, null, null, Now);
        dbContext.TravelerProfiles.Add(profile);
        await dbContext.SaveChangesAsync();
    }

    private static int Minutes(Itinerary itinerary, long poiId)
    {
        var item = itinerary.Items.Single(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId == poiId);
        return item.StayDurationMinutes;
    }

    [Fact]
    public async Task Regenerate_Relaxed_ScalesOptionalPlaces_AndKeepsMandatory()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");
        var source = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));

        var regenerated = await Service(dbContext).CreateRegeneratedVersionAsync(source, request, CancellationToken.None);

        regenerated.IsSuccess.Should().BeTrue(regenerated.ErrorMessage);
        Minutes(regenerated.Value, museum.Id).Should().Be(60);
        regenerated.Value.Items.Should().Contain(item => item.PointOfInterestId == park.Id, "the day has room for the park");
        Minutes(regenerated.Value, park.Id).Should().Be(70);
    }

    [Fact]
    public async Task Regenerate_Moderate_KeepsEveryCatalogDuration()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Moderate);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");
        var source = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));

        var regenerated = await Service(dbContext).CreateRegeneratedVersionAsync(source, request, CancellationToken.None);

        regenerated.IsSuccess.Should().BeTrue(regenerated.ErrorMessage);
        Minutes(regenerated.Value, museum.Id).Should().Be(60);
        Minutes(regenerated.Value, park.Id).Should().Be(60);
    }

    [Fact]
    public async Task Adjust_Relaxed_ScalesAnOptionalPlaceAddedByTheTraveler_AndKeepsMandatory()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var bridge = await AddPoiAsync(dbContext, "Dragon Bridge", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));

        var adjusted = await Service(dbContext).CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)],
            CancellationToken.None);

        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);
        Minutes(adjusted.Value, museum.Id).Should().Be(60);
        Minutes(adjusted.Value, bridge.Id).Should().Be(70);
    }

    [Fact]
    public async Task EvaluateStopVariants_Relaxed_UsesTheScaledDuration()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var bridge = await AddPoiAsync(dbContext, "Dragon Bridge", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");

        var evaluations = await Service(dbContext).EvaluateStopVariantsAsync(
            request,
            [[new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)]],
            CancellationToken.None);

        evaluations.IsSuccess.Should().BeTrue(evaluations.ErrorMessage);
        var plan = evaluations.Value[0].Plan;
        plan.Should().NotBeNull();
        StayOf(plan!, museum.Id).Should().Be(60);
        StayOf(plan!, bridge.Id).Should().Be(70);
    }

    [Fact]
    public async Task EvaluateStopVariants_WithAnAnchor_Relaxed_UsesTheScaledDurationForOptionalPlaces()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var bridge = await AddPoiAsync(dbContext, "Dragon Bridge", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");
        var anchor = new EvaluationAnchor(
            request.StartAtUtc,
            new RoutePoint(StartLatitude, StartLongitude),
            300,
            null,
            10m,
            new RoutePoint(StartLatitude, StartLongitude));

        var evaluations = await Service(dbContext).EvaluateStopVariantsAsync(
            request,
            [[new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)]],
            CancellationToken.None,
            anchor: anchor);

        evaluations.IsSuccess.Should().BeTrue(evaluations.ErrorMessage);
        var plan = evaluations.Value[0].Plan;
        plan.Should().NotBeNull();
        StayOf(plan!, museum.Id).Should().Be(60);
        StayOf(plan!, bridge.Id).Should().Be(70);
    }

    [Fact]
    public async Task SpareTimeFill_Relaxed_ReportsTheSimulatedStayNotTheCatalogAverage()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var nearby = await AddPoiAsync(dbContext, "Riverside Park", 16.0480m, 108.2070m, "Nature");
        var request = await AddRequestAsync(dbContext, 300);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240, false));
        var service = Service(dbContext);
        var adjusted = await service.CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 45)],
            CancellationToken.None);
        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);
        await dbContext.SaveChangesAsync();

        var suggestions = await service.SuggestSpareTimeFillAsync(
            adjusted.Value,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 45)],
            CancellationToken.None);

        suggestions.Candidates.Select(candidate => candidate.Poi.Id).Should().Equal(nearby.Id);
        suggestions.Candidates[0].StayDurationMinutes.Should().Be(70);
    }

    // AC-A2.2: minutes the traveler typed win over the policy on every path, and survive a pace change.
    [Fact]
    public async Task Regenerate_CustomStay_WinsOverThePolicy_EvenForAMandatoryPlace()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");
        var source = await AddItineraryAsync(dbContext, request, (museum.Id, 45, true));

        var regenerated = await Service(dbContext).CreateRegeneratedVersionAsync(source, request, CancellationToken.None);

        regenerated.IsSuccess.Should().BeTrue(regenerated.ErrorMessage);
        Minutes(regenerated.Value, museum.Id).Should().Be(45);
        Minutes(regenerated.Value, park.Id).Should().Be(70);
    }

    [Fact]
    public async Task Adjust_CustomStay_WinsOverThePolicy_AndTheOtherPlaceStillScales()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (park.Id, 60, false));

        var adjusted = await Service(dbContext).CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id, StayMinutes: 45), new ItineraryStop(park.Id)],
            CancellationToken.None);

        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);
        Minutes(adjusted.Value, museum.Id).Should().Be(45);
        Minutes(adjusted.Value, park.Id).Should().Be(70);
    }

    [Fact]
    public async Task Regenerate_CustomStay_SurvivesAPaceChange()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");
        var source = await AddItineraryAsync(dbContext, request, (museum.Id, 45, true));
        var service = Service(dbContext);
        var moderate = TravelerProfile.CreateEmpty(42, Now);
        moderate.ReplacePreferences(null, null, TravelerPace.Moderate, null, null, Now);
        dbContext.TravelerProfiles.Add(moderate);
        await dbContext.SaveChangesAsync();

        var before = await service.CreateRegeneratedVersionAsync(source, request, CancellationToken.None);
        moderate.ReplacePreferences(null, null, TravelerPace.Relaxed, null, null, Now);
        await dbContext.SaveChangesAsync();
        var after = await service.CreateRegeneratedVersionAsync(source, request, CancellationToken.None);

        before.IsSuccess.Should().BeTrue(before.ErrorMessage);
        after.IsSuccess.Should().BeTrue(after.ErrorMessage);
        Minutes(before.Value, museum.Id).Should().Be(45);
        Minutes(after.Value, museum.Id).Should().Be(45);
        // The pace change is real: the optional place grew while the typed minutes did not move.
        Minutes(before.Value, park.Id).Should().Be(60);
        Minutes(after.Value, park.Id).Should().Be(70);
    }

    // AC-A2.6 (d): an itinerary saved at catalog minutes grows by the pace factor the first time it is edited.
    [Fact]
    public async Task Adjust_RelaxedItineraryCreatedBeforeThePolicy_GrowsOnTheFirstEdit()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (park.Id, 60, false));

        var adjusted = await Service(dbContext).CreateAdjustedVersionAsync(
            original,
            request,
            [new ItineraryStop(museum.Id), new ItineraryStop(park.Id)],
            CancellationToken.None);

        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);
        Minutes(adjusted.Value, museum.Id).Should().Be(60);
        Minutes(adjusted.Value, park.Id).Should().Be(70);
    }

    // Review focus 2: a mandatory place removed and added back never crashes and keeps its catalog duration.
    [Fact]
    public async Task Adjust_MandatoryPlaceRemovedThenAddedBack_KeepsItsDuration()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, 480, $"[{museum.Id}]");
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (park.Id, 60, false));
        var service = Service(dbContext);

        var removed = await service.CreateAdjustedVersionAsync(original, request, [new ItineraryStop(park.Id)], CancellationToken.None);
        var addedBack = await service.EvaluateStopVariantsAsync(
            request,
            [[new ItineraryStop(park.Id), new ItineraryStop(museum.Id)]],
            CancellationToken.None);

        removed.IsSuccess.Should().BeTrue(removed.ErrorMessage);
        Minutes(removed.Value, park.Id).Should().Be(70);
        addedBack.IsSuccess.Should().BeTrue(addedBack.ErrorMessage);
        StayOf(addedBack.Value[0].Plan!, museum.Id).Should().Be(60);
        StayOf(addedBack.Value[0].Plan!, park.Id).Should().Be(70);
    }

    // AC-A2.4: a scaled stay is compressed like any other stay when the day is tight, and the plan stays valid.
    [Fact]
    public async Task EvaluateStopVariants_RelaxedStayThatDoesNotFit_IsCompressedAndPlanStaysValid()
    {
        await using var dbContext = TestDbContext.Create();
        await SaveProfileAsync(dbContext, TravelerPace.Relaxed);
        var museum = await AddPoiAsync(dbContext, "Cham Museum");
        var park = await AddPoiAsync(dbContext, "Riverside Park", 16.0480m, 108.2070m);
        // 10 + 60 + 10 + 70 + 10 = 160 minutes with the scaled park; 150 forces a 10 minute cut.
        var request = await AddRequestAsync(dbContext, 150, $"[{museum.Id}]");

        var evaluations = await Service(dbContext).EvaluateStopVariantsAsync(
            request,
            [[new ItineraryStop(museum.Id), new ItineraryStop(park.Id)]],
            CancellationToken.None);

        evaluations.IsSuccess.Should().BeTrue(evaluations.ErrorMessage);
        var plan = evaluations.Value[0].Plan;
        plan.Should().NotBeNull(evaluations.Value[0].Infeasibility?.Reason);
        StayOf(plan!, park.Id).Should().BeInRange(53, 69);
        plan!.TotalDurationMinutes.Should().BeLessThanOrEqualTo(150);
    }

    private static int StayOf(GeneratedItineraryPlan plan, long poiId)
    {
        var item = plan.Items.Single(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId == poiId);
        return (int)(item.PlannedDepartureUtc - item.PlannedArrivalUtc).TotalMinutes;
    }

    private static async Task<SchedulingRequest> AddRequestAsync(
        TestDbContext dbContext,
        int availableMinutes,
        string mandatoryPoiIdsJson = "[]")
    {
        var request = SchedulingRequest.Create(
            42,
            Guid.NewGuid(),
            new string('a', SchedulingRequest.RequestHashLength),
            Now.AddHours(1),
            "Asia/Ho_Chi_Minh",
            StartLatitude,
            StartLongitude,
            StartLatitude,
            StartLongitude,
            null,
            true,
            availableMinutes,
            TransportMode.Motorbike,
            10m,
            800_000m,
            mandatoryPoiIdsJson,
            RestPreference.None,
            Now.AddHours(-12));
        var generationOwnerId = Guid.NewGuid();
        request.ClaimGeneration(generationOwnerId, Now.AddHours(-11), Now.AddHours(-12));
        request.CompleteGeneration(generationOwnerId, Now.AddHours(-12));
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();
        return request;
    }

    private static async Task<Itinerary> AddItineraryAsync(
        TestDbContext dbContext,
        SchedulingRequest request,
        params (long PoiId, int StayMinutes, bool Custom)[] visits)
    {
        var itinerary = Itinerary.CreateCspGenerated(
            request,
            "Generated trip",
            request.StartAtUtc,
            request.StartAtUtc.AddMinutes(request.AvailableMinutes),
            1);
        var arrival = request.StartAtUtc.AddMinutes(10);
        for (var index = 0; index < visits.Length; index++)
        {
            var item = ItineraryItem.CreateVisit(
                index + 1,
                visits[index].PoiId,
                arrival,
                arrival.AddMinutes(visits[index].StayMinutes),
                false,
                60_000m,
                "Suggested nearby location");
            item.MarkOrigin(isStayCustom: visits[index].Custom, addedByFill: false);
            itinerary.AddItem(item);
            arrival = arrival.AddMinutes(visits[index].StayMinutes + 10);
        }

        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();
        return itinerary;
    }

    private static async Task<PointOfInterest> AddPoiAsync(
        TestDbContext dbContext,
        string poiName,
        decimal latitude = StartLatitude,
        decimal longitude = StartLongitude,
        string category = "Culture")
    {
        var poi = PointOfInterest.Create(
            PoiCategory.Create(category, null),
            poiName,
            latitude,
            longitude,
            1,
            Now,
            averageVisitDurationMinutes: 60);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/poi", Now);
        foreach (byte day in new byte[] { 1, 2 })
        {
            poi.AddOpeningHour(PoiOpeningHour.Create(day, new TimeOnly(5, 0), new TimeOnly(20, 0), false));
        }

        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        return poi;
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
}