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
        var source = await AddItineraryAsync(dbContext, request, (museum.Id, 60));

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
        var source = await AddItineraryAsync(dbContext, request, (museum.Id, 60));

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
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60));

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
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240));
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
        params (long PoiId, int StayMinutes)[] visits)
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
            item.MarkOrigin(isStayCustom: false, addedByFill: false);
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