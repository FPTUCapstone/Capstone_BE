using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.SystemConfigs.Common;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Preview;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Preview;

/// <summary>
/// The trip starts on Tuesday 2026-10-20 at 08:00 in Vietnam; the clock is a day earlier. The places are 90 minutes
/// apart and 5 from the start and the end, the same roads as in <see cref="PlanFeasibilityAnalyzerTests"/>.
/// </summary>
// Creating a trip here records funnel metrics, which other classes of this collection count.
[Collection("SchedulingFunnelTelemetry")]
public sealed class PreviewSchedulingRequestQueryHandlerTests
{
    private static readonly DateTimeOffset StartAt = new(2026, 10, 20, 8, 0, 0, TimeSpan.FromHours(7));

    private readonly FakeDateTimeProvider _clock = new() { UtcNow = new DateTimeOffset(2026, 10, 19, 0, 0, 0, TimeSpan.Zero) };

    [Fact]
    public async Task Preview_NeverWritesAnything()
    {
        await using var dbContext = TestDbContext.Create();
        var far = await SeedFarPlacesAsync(dbContext);
        dbContext.ChangeTracker.Clear();
        var saves = 0;
        dbContext.SavingChanges += (_, _) => saves++;

        var result = await PreviewAsync(dbContext, Command(far), FarApart());

        result.IsSuccess.Should().BeTrue();
        result.Value.Feasible.Should().BeFalse();
        result.Value.Options.Should().NotBeEmpty();
        saves.Should().Be(0);
        (await dbContext.SchedulingRequests.CountAsync()).Should().Be(0);
        (await dbContext.Itineraries.CountAsync()).Should().Be(0);
        dbContext.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task Preview_WithoutChosenPlaces_IsFeasibleWithoutAskingRouting()
    {
        await using var dbContext = TestDbContext.Create();
        var roads = FarApart();

        var result = await PreviewAsync(dbContext, Command([]), roads);

        result.Value.Should().Be(new PlanFeasibility(true, null, [], []));
        roads.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Preview_WhenTheChosenPlacesFit_IsFeasibleWithoutOptions()
    {
        await using var dbContext = TestDbContext.Create();
        var places = new[] { await SeedPlaceAsync(dbContext, "Museum 1", 60), await SeedPlaceAsync(dbContext, "Museum 2", 60) };

        var result = await PreviewAsync(dbContext, Command(Ids(places)), new Roads(5));

        result.Value.Feasible.Should().BeTrue();
        result.Value.Options.Should().BeEmpty();
        result.Value.BlockedPlaces.Should().BeEmpty();
    }

    [Theory]
    [InlineData(StopInfeasibilityReasons.Inactive)]
    [InlineData(StopInfeasibilityReasons.NoOpeningHours)]
    [InlineData(StopInfeasibilityReasons.Accommodation)]
    public async Task Preview_UnavailableChosenPlace_IsReportedAndDroppable(string reason)
    {
        await using var dbContext = TestDbContext.Create();
        var good = await SeedPlaceAsync(dbContext, "Museum 1", 60);
        var unavailable = reason switch
        {
            StopInfeasibilityReasons.Inactive => await SeedPlaceAsync(dbContext, "Closed down", 60, deactivate: true),
            StopInfeasibilityReasons.NoOpeningHours => await SeedPlaceAsync(dbContext, "No hours", 60, withHours: false),
            _ => await SeedPlaceAsync(dbContext, "Hotel Lux", 60, category: "Hotel"),
        };
        var command = Command([good.Id, unavailable.Id]);

        var result = await PreviewAsync(dbContext, command, new Roads(5));

        result.IsSuccess.Should().BeTrue();
        result.Value.Feasible.Should().BeFalse();
        result.Value.RequiredMinutes.Should().BeNull();
        // The name of a place that is not public is not given out.
        var expectedName = reason == StopInfeasibilityReasons.Inactive ? string.Empty : unavailable.Name;
        result.Value.BlockedPlaces.Should().Equal(new BlockedPlace(unavailable.Id, expectedName, reason, null));
        var drop = result.Value.Options.Should().ContainSingle().Subject;
        drop.Kind.Should().Be(PlanOptionKind.DropPlaces);
        drop.MandatoryPoiIds.Should().Equal(good.Id);
        drop.DroppedPoiIds.Should().Equal(unavailable.Id);
        drop.StartAtUtc.Should().Be(StartAt);
        drop.AvailableMinutes.Should().Be(command.AvailableMinutes);
        await AssertEveryOfferCanBeCreatedAsync(dbContext, result.Value, command, new Roads(5), new SchedulingGenerationOptions());

        // The same request, created as it is, is refused for the reason the preview gave.
        var refused = await CreateHandler(dbContext, new Roads(5), new SchedulingGenerationOptions())
            .Handle(command, CancellationToken.None);
        refused.IsFailure.Should().BeTrue();
        refused.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
    }

    /// <summary>
    /// Creation asks for the accommodation before the status, so an inactive hotel is Accommodation in both; its name is
    /// still not given out.
    /// </summary>
    [Theory]
    [InlineData("Museum", StopInfeasibilityReasons.Inactive)]
    [InlineData("Hotel", StopInfeasibilityReasons.Accommodation)]
    public async Task Preview_InactivePlace_IsBlockedWithAnEmptyName(string category, string reason)
    {
        await using var dbContext = TestDbContext.Create();
        var good = await SeedPlaceAsync(dbContext, "Museum 1", 60);
        var inactive = await SeedPlaceAsync(dbContext, "Secret closed place", 60, category: category, deactivate: true);

        var result = await PreviewAsync(dbContext, Command([good.Id, inactive.Id]), new Roads(5));

        result.Value.BlockedPlaces.Should().Equal(new BlockedPlace(inactive.Id, string.Empty, reason, null));
    }

    [Fact]
    public async Task Preview_UnavailablePlaceAndTightWindow_EveryOptionDropsTheUnavailablePlace()
    {
        await using var dbContext = TestDbContext.Create();
        var far = await SeedFarPlacesAsync(dbContext);
        var inactive = await SeedPlaceAsync(dbContext, "Closed down", 60, deactivate: true);
        var command = Command([.. far, inactive.Id]);

        var result = await PreviewAsync(dbContext, command, FarApart());

        result.Value.Feasible.Should().BeFalse();
        result.Value.BlockedPlaces.Should().ContainSingle(place => place.PoiId == inactive.Id)
            .Which.Reason.Should().Be(StopInfeasibilityReasons.Inactive);
        result.Value.Options.Should().OnlyContain(option =>
            option.DroppedPoiIds.Contains(inactive.Id) && !option.MandatoryPoiIds.Contains(inactive.Id));
        result.Value.Options.Select(option => option.Kind).Should().Contain(PlanOptionKind.EndLater);
        await AssertEveryOfferCanBeCreatedAsync(dbContext, result.Value, command, FarApart(), new SchedulingGenerationOptions());
    }

    [Fact]
    public async Task Preview_EveryChosenPlaceUnavailable_ReportsThemWithoutOptions()
    {
        await using var dbContext = TestDbContext.Create();
        var inactive = await SeedPlaceAsync(dbContext, "Closed down", 60, deactivate: true);

        var result = await PreviewAsync(dbContext, Command([inactive.Id, 9_999]), new Roads(5));

        result.Value.Feasible.Should().BeFalse();
        result.Value.Options.Should().BeEmpty();
        result.Value.BlockedPlaces.Should().Equal(
            new BlockedPlace(inactive.Id, string.Empty, StopInfeasibilityReasons.Inactive, null),
            new BlockedPlace(9_999, string.Empty, StopInfeasibilityReasons.Inactive, null));
    }

    /// <summary>A place with no opening hours on the day of the trip has no closing time to name.</summary>
    [Fact]
    public async Task Preview_PlaceWithNoHoursThatDay_IsClosedThatDayWithoutAClosingTime()
    {
        await using var dbContext = TestDbContext.Create();
        var open = await SeedPlaceAsync(dbContext, "Museum 1", 60);
        var wednesdayOnly = await SeedPlaceAsync(dbContext, "Wednesday only", 60, openDay: 3);
        var command = Command([open.Id, wednesdayOnly.Id]);

        var result = await PreviewAsync(dbContext, command, new Roads(5));

        result.Value.Feasible.Should().BeFalse();
        var blocked = result.Value.BlockedPlaces.Should().ContainSingle().Subject;
        (blocked with { OpenDays = null }).Should().Be(
            new BlockedPlace(wednesdayOnly.Id, wednesdayOnly.Name, StopInfeasibilityReasons.ClosedThatDay, null));
        blocked.OpenDays.Should().Equal(3);
        result.Value.Options.Should().ContainSingle().Which.DroppedPoiIds.Should().Equal(wednesdayOnly.Id);
        await AssertEveryOfferCanBeCreatedAsync(dbContext, result.Value, command, new Roads(5), new SchedulingGenerationOptions());
    }

    /// <summary>
    /// Creation also adds the places it suggests. A rest place on the way between two chosen places is used for the
    /// automatic rest and costs ten minutes more than a free rest, so the tightest offer must still be creatable.
    /// </summary>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public async Task EveryOffer_CanBeCreated(bool lunchBreak, bool csp, bool withRestPlace)
    {
        await using var dbContext = TestDbContext.Create();
        var rest = withRestPlace
            ? await SeedPlaceAsync(dbContext, "Rest area on the way", 30, category: "Rest area", lat: 16.0472m)
            : null;
        var far = await SeedFarPlacesAsync(dbContext);
        var command = Command(far, lunchBreak: lunchBreak);
        var options = csp
            ? new SchedulingGenerationOptions
            {
                SolverMode = SchedulingSolverMode.Csp,
                Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
            }
            : new SchedulingGenerationOptions();
        Roads RoadsWithRest() => new((from, to) =>
            from.PoiId is null || to.PoiId is null ? 5 : from.PoiId == rest?.Id || to.PoiId == rest?.Id ? 45 : 90);

        var result = await PreviewAsync(dbContext, command, RoadsWithRest(), options);

        result.IsSuccess.Should().BeTrue();
        result.Value.Feasible.Should().BeFalse();
        result.Value.Options.Select(option => option.Kind).Should().Contain(
            [PlanOptionKind.EndLater, PlanOptionKind.StartEarlier, PlanOptionKind.DropPlaces]);
        await AssertEveryOfferCanBeCreatedAsync(dbContext, result.Value, command, RoadsWithRest(), options);
    }

    /// <summary>
    /// The first visit ends at 10:45 and the next one is far and long, so the plan keeps a lunch break from 11:00: the
    /// offers are run with it and each created plan has it exactly once, in the wording of the traveler.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryOffer_WithLunchInThePlan_CanBeCreatedWithTheBreak(bool csp)
    {
        await using var dbContext = TestDbContext.Create();
        var rest = await SeedPlaceAsync(dbContext, "Rest area on the way", 30, category: "Rest area", lat: 16.0472m);
        var chosen = Ids(
        [
            await SeedPlaceAsync(dbContext, "Far 1", 150, lon: 108.2068m),
            await SeedPlaceAsync(dbContext, "Far 2", 150, lon: 108.2069m),
            await SeedPlaceAsync(dbContext, "Far 3", 150, lon: 108.2070m),
        ]);
        var command = Command(chosen);
        var options = csp
            ? new SchedulingGenerationOptions
            {
                SolverMode = SchedulingSolverMode.Csp,
                Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
            }
            : new SchedulingGenerationOptions();
        Roads RoadsWithRest() => new((from, to) =>
            from.PoiId is null || to.PoiId is null ? 5 : from.PoiId == rest.Id || to.PoiId == rest.Id ? 45 : 90);

        var result = await PreviewAsync(dbContext, command, RoadsWithRest(), options);

        result.Value.Feasible.Should().BeFalse();
        var lunches = new List<int>();
        await AssertEveryOfferCanBeCreatedAsync(
            dbContext,
            result.Value,
            command,
            RoadsWithRest(),
            options,
            (_, created) => lunches.Add(created.Items.Count(item => item.RecommendationReason == RestStopReasons.Lunch)));
        lunches.Should().OnlyContain(count => count <= 1).And.Contain(1);
    }

    /// <summary>
    /// An admin slowed the motorbike to 20 km/h (the roads take 1.5 times as long) and set 20 minutes between stops.
    /// The preview judges with both, as creation does: it answers what a preview over roads already slowed, with that
    /// buffer configured, answers, and every offer it makes is created.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryOffer_WithTheAdminsAlgorithmParameters_CanBeCreated(bool shorterVisits)
    {
        await using var dbContext = TestDbContext.Create();
        var far = await SeedFarPlacesAsync(dbContext);
        var command = Command(far, shorterVisits: shorterVisits);
        static Roads SlowedFarApart() => new((from, to) => from.PoiId is null || to.PoiId is null ? 8 : 135);
        var withoutParameters = await PreviewAsync(dbContext, command, FarApart());
        var asConfigured = await PreviewAsync(
            dbContext,
            command,
            SlowedFarApart(),
            new SchedulingGenerationOptions { TransitionBufferMinutes = 20 });

        var updatedAt = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        dbContext.SystemConfigs.AddRange(
            new SystemConfig(AlgorithmParameterDefinitions.DefaultTravelSpeedKmhKey, "20", null, null, updatedAt),
            new SystemConfig(AlgorithmParameterDefinitions.BufferTimeMinutesKey, "20", null, null, updatedAt));
        await dbContext.SaveChangesAsync();

        var result = await PreviewAsync(dbContext, command, FarApart());

        result.IsSuccess.Should().BeTrue();
        result.Value.Feasible.Should().BeFalse();
        result.Value.Should().BeEquivalentTo(asConfigured.Value, config => config.WithStrictOrdering());
        result.Value.Should().NotBeEquivalentTo(withoutParameters.Value);
        // Slower roads and longer buffers need a longer day.
        result.Value.Options.Single(option => option.Kind == PlanOptionKind.EndLater).AvailableMinutes
            .Should().BeGreaterThan(withoutParameters.Value.Options
                .Single(option => option.Kind == PlanOptionKind.EndLater).AvailableMinutes);
        await AssertEveryOfferCanBeCreatedAsync(dbContext, result.Value, command, FarApart(), new SchedulingGenerationOptions());
    }

    /// <summary>R1: with shorter visits allowed they are tried first, and every offer keeps the flag.</summary>
    [Fact]
    public async Task AllowShorterVisits_FitsByShorteningWithoutOptions_OtherwiseOffersKeepTheFlag()
    {
        await using var dbContext = TestDbContext.Create();
        var two = new[] { await SeedPlaceAsync(dbContext, "Museum 1", 120), await SeedPlaceAsync(dbContext, "Museum 2", 120) };
        // 15 + 120 + 15 + 120 + 20 = 290 minutes of 270: twenty minutes of visits can go.
        var tight = Command(Ids(two), minutes: 270, shorterVisits: true);

        var fits = await PreviewAsync(dbContext, tight, new Roads(5));
        var withoutFlag = await PreviewAsync(dbContext, tight with { AllowShorterVisits = false }, new Roads(5));

        fits.Value.Should().Be(new PlanFeasibility(true, null, [], []));
        withoutFlag.Value.Options.Should().Contain(option => option.Kind == PlanOptionKind.ShorterVisits);

        var far = await SeedFarPlacesAsync(dbContext);
        var farCommand = Command(far, shorterVisits: true);
        var doesNotFit = await PreviewAsync(dbContext, farCommand, FarApart());

        doesNotFit.Value.Feasible.Should().BeFalse();
        doesNotFit.Value.Options.Should().NotBeEmpty().And.OnlyContain(option => option.AllowShorterVisits);
        await AssertEveryOfferCanBeCreatedAsync(dbContext, doesNotFit.Value, farCommand, FarApart(), new SchedulingGenerationOptions());
    }

    [Fact]
    public async Task Preview_BuildsTheInputOfCreation()
    {
        await using var dbContext = TestDbContext.Create();
        var chosen = await SeedPlaceAsync(dbContext, "Museum 1", 90);
        var endPlace = await SeedPlaceAsync(dbContext, "End place", 60);
        var command = Command([chosen.Id], lunchBreak: true) with
        {
            EndPoiId = endPlace.Id,
            ReturnToStart = false,
            StartLatitude = 16.05440049m,
            RestPreference = RestPreference.Frequent,
            BudgetVnd = 500_000m,
        };
        var roads = FarApart();

        await PreviewAsync(dbContext, command, roads);

        // The points of the chosen-only input: the start as creation normalizes it, the chosen place, the chosen end.
        roads.Requests.Should().ContainSingle().Which.Should().Equal(
            new RoutePoint(16.0544m, 108.2022m), new RoutePoint(chosen.Latitude, chosen.Longitude, chosen.Id),
            new RoutePoint(endPlace.Latitude, endPlace.Longitude, endPlace.Id));
        var input = CreateSchedulingRequestCommandHandler.BuildInput(
            CreateSchedulingRequestCommandHandler.CanonicalSchedulingRequest.From(command),
            TimeZoneInfo.FindSystemTimeZoneById(command.TimeZoneId), endPlace, [], new HashSet<string>());
        input.LunchBreak.Should().BeTrue();
        input.StartAtUtc.Should().Be(StartAt);
        input.AvailableMinutes.Should().Be(command.AvailableMinutes);
        input.BudgetVnd.Should().Be(500_000m);
        input.RestPreference.Should().Be(RestPreference.Frequent);
        input.End.Should().Be(new RoutePoint(endPlace.Latitude, endPlace.Longitude, endPlace.Id));
    }

    [Fact]
    public async Task Preview_UnavailableEndPlace_FailsLikeCreation()
    {
        await using var dbContext = TestDbContext.Create();
        var chosen = await SeedPlaceAsync(dbContext, "Museum 1", 60);
        var command = Command([chosen.Id]) with { EndPoiId = 9_999, ReturnToStart = false };

        var preview = await PreviewAsync(dbContext, command, new Roads(5));
        var created = await CreateHandler(dbContext, new Roads(5), new SchedulingGenerationOptions())
            .Handle(command, CancellationToken.None);

        preview.IsFailure.Should().BeTrue();
        preview.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        preview.ErrorMessage.Should().Be(created.ErrorMessage);
    }

    [Fact]
    public async Task Preview_UnsupportedTransportMode_FailsLikeCreation()
    {
        await using var dbContext = TestDbContext.Create();
        var chosen = await SeedPlaceAsync(dbContext, "Museum 1", 60);
        var command = Command([chosen.Id]) with { TransportMode = TransportMode.PublicTransit };
        var roads = new Roads(5) { SupportsPublicTransit = false };

        var preview = await PreviewAsync(dbContext, command, roads);
        var created = await CreateHandler(dbContext, roads, new SchedulingGenerationOptions())
            .Handle(command, CancellationToken.None);

        preview.IsFailure.Should().BeTrue();
        preview.ErrorCode.Should().Be(SchedulingErrorCodes.ConstraintsInfeasible);
        preview.ErrorMessage.Should().Be(created.ErrorMessage);
    }

    [Fact]
    public async Task Preview_RoutingFailure_FailsLikeCreation()
    {
        await using var dbContext = TestDbContext.Create();
        var chosen = await SeedPlaceAsync(dbContext, "Museum 1", 60);
        var command = Command([chosen.Id]);
        var roads = new Roads(5) { Failure = new RouteDurationProviderException("Mapbox", RouteDurationProviderFailureKind.Timeout, "down", new TimeoutException()) };

        var preview = await PreviewAsync(dbContext, command, roads);
        var created = await CreateHandler(dbContext, roads, new SchedulingGenerationOptions())
            .Handle(command, CancellationToken.None);

        preview.IsFailure.Should().BeTrue();
        preview.ErrorCode.Should().Be(SchedulingErrorCodes.RoutingProviderUnavailable);
        preview.ErrorMessage.Should().Be(created.ErrorMessage);
    }

    [Fact]
    public async Task Preview_AsksRoutingOnlyOnce()
    {
        await using var dbContext = TestDbContext.Create();
        var far = await SeedFarPlacesAsync(dbContext);
        var roads = FarApart();

        await PreviewAsync(dbContext, Command(far, shorterVisits: true), roads);

        roads.Requests.Should().ContainSingle();
    }

    private Task<Result<PlanFeasibility>> PreviewAsync(
        TestDbContext dbContext,
        CreateSchedulingRequestCommand command,
        Roads roads,
        SchedulingGenerationOptions? options = null) =>
        new PreviewSchedulingRequestQueryHandler(dbContext, _clock, roads, options ?? new SchedulingGenerationOptions())
            .Handle(new PreviewSchedulingRequestQuery(command), CancellationToken.None);

    private CreateSchedulingRequestCommandHandler CreateHandler(
        TestDbContext dbContext, Roads roads, SchedulingGenerationOptions options) =>
        new(
            dbContext,
            _clock,
            roads,
            new NoOpSchedulingRequestLock(),
            new PoiRankingOrchestrator(
                new PersonalBehaviorFeatureAggregator(dbContext),
                new HalfScoreRankingProvider(),
                new PersonalizationRankingOptions(),
                providerEnabled: true,
                NullLogger<PoiRankingOrchestrator>.Instance),
            options);

    /// <summary>Creates the trip of each offer, with what the offer carries and nothing else changed.</summary>
    private async Task AssertEveryOfferCanBeCreatedAsync(
        TestDbContext dbContext,
        PlanFeasibility feasibility,
        CreateSchedulingRequestCommand command,
        Roads roads,
        SchedulingGenerationOptions options,
        Action<PlanOption, SchedulingResponseDto>? inspect = null)
    {
        feasibility.Options.Should().NotBeEmpty();
        var handler = CreateHandler(dbContext, roads, options);
        foreach (var option in feasibility.Options)
        {
            var created = await handler.Handle(
                command with
                {
                    IdempotencyKey = Guid.NewGuid(),
                    StartAt = option.StartAtUtc,
                    AvailableMinutes = option.AvailableMinutes,
                    MandatoryPoiIds = option.MandatoryPoiIds.ToArray(),
                    AllowShorterVisits = option.AllowShorterVisits,
                    BudgetVnd = option.BudgetVnd,
                },
                CancellationToken.None);

            created.IsSuccess.Should().BeTrue(
                $"the {option.Kind} offer (start {option.StartAtUtc:O}, {option.AvailableMinutes} minutes) must be creatable: {created.ErrorMessage}");
            inspect?.Invoke(option, created.Value);
        }
    }

    private static CreateSchedulingRequestCommand Command(
        IReadOnlyCollection<long> chosen,
        int minutes = 480,
        bool lunchBreak = true,
        bool shorterVisits = false) =>
        new(
            TravelerUserId: 42,
            IdempotencyKey: Guid.NewGuid(),
            StartAt: StartAt,
            TimeZoneId: "Asia/Ho_Chi_Minh",
            StartLatitude: 16.0544m,
            StartLongitude: 108.2022m,
            ExplorationLatitude: 16.0471m,
            ExplorationLongitude: 108.2068m,
            EndPoiId: null,
            ReturnToStart: true,
            AvailableMinutes: minutes,
            TransportMode: TransportMode.Motorbike,
            SearchRadiusKm: 10m,
            BudgetVnd: null,
            MandatoryPoiIds: chosen,
            RestPreference: RestPreference.Auto,
            AllowShorterVisits: shorterVisits,
            LunchBreak: lunchBreak);

    private static long[] Ids(IEnumerable<PointOfInterest> places) => places.Select(place => place.Id).ToArray();

    /// <summary>Three places of two hours each; 90 minutes between any two of them.</summary>
    private static async Task<long[]> SeedFarPlacesAsync(TestDbContext dbContext) =>
        Ids(
        [
            await SeedPlaceAsync(dbContext, "Far 1", 120, lon: 108.2068m),
            await SeedPlaceAsync(dbContext, "Far 2", 120, lon: 108.2069m),
            await SeedPlaceAsync(dbContext, "Far 3", 120, lon: 108.2070m),
        ]);

    private static async Task<PointOfInterest> SeedPlaceAsync(
        TestDbContext dbContext,
        string name,
        int visitMinutes,
        string category = "Museum",
        decimal lat = 16.0471m,
        decimal lon = 108.2068m,
        bool withHours = true,
        byte openDay = 2,
        bool deactivate = false)
    {
        var poi = PointOfInterest.Create(
            PoiCategory.Create(category, null),
            name,
            lat,
            lon,
            1,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            averageVisitDurationMinutes: visitMinutes);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/place", DateTimeOffset.UtcNow);
        if (withHours)
        {
            poi.AddOpeningHour(PoiOpeningHour.Create(openDay, new TimeOnly(0, 0), new TimeOnly(23, 59), false));
        }

        if (deactivate)
        {
            poi.TryDeactivate(DateTimeOffset.UtcNow);
        }

        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        return poi;
    }

    private static Roads FarApart() => new((from, to) => from.PoiId is null || to.PoiId is null ? 5 : 90);

    private sealed class NoOpSchedulingRequestLock : ISchedulingRequestLock
    {
        public Task AcquireAsync(long travelerUserId, Guid idempotencyKey, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class HalfScoreRankingProvider : IPoiRankingProvider
    {
        public Task<Result<PoiRankingResult>> RankAsync(PoiRankingRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Success(new PoiRankingResult(
                request.Candidates.Select(candidate => new PoiRankingItem(candidate.PoiId, 0.5m, null)).ToArray())));
    }

    /// <summary>Road minutes between two points; null means there is no road.</summary>
    private sealed class Roads(Func<RoutePoint, RoutePoint, int?> minutes) : IRouteDurationProvider
    {
        public Roads(int everyLeg)
            : this((_, _) => everyLeg)
        {
        }

        public List<IReadOnlyList<RoutePoint>> Requests { get; } = [];

        public bool SupportsPublicTransit { get; init; } = true;

        public Exception? Failure { get; init; }

        public bool SupportsTransportMode(TransportMode transportMode) =>
            transportMode != TransportMode.PublicTransit || SupportsPublicTransit;

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode transportMode, CancellationToken cancellationToken)
        {
            Requests.Add(points.ToArray());
            if (Failure is not null)
            {
                return Task.FromException<RouteDurationMatrix>(Failure);
            }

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