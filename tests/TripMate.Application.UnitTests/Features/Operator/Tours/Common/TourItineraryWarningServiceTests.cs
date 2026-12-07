using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.Operator.Tours.Create;
using TripMate.Application.Features.Operator.Tours.Get;
using TripMate.Application.Features.Operator.Tours.Update;
using TripMate.Application.Features.Operator.Tours.Warnings;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Operator.Tours.Common;

public sealed class TourItineraryWarningServiceTests
{
    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    public async Task EvaluateAsync_ProviderHttpFailure_ReportsUnknownAndRetriesWithoutCaching(int statusCode)
    {
        await using var db = TestDbContext.Create();
        await SeedTwoActivePoisAsync(db, 10, "A", 16.068m, 108.224m, 20, "B", 16.059m, 108.246m);
        int attempt = 0;
        var provider = new CountingRouteDurationProvider((_, _, _) =>
        {
            if (++attempt == 1)
            {
                throw new HttpRequestException("Routing unavailable", null, (System.Net.HttpStatusCode)statusCode);
            }
            return Task.FromResult(RouteDurationMatrix.Create(new[,] { { 0, 120 }, { 120, 0 } }));
        });
        var service = new TourItineraryWarningService(db, provider, new InMemoryTestRouteCache());
        TourItineraryItemFact[] items =
        [
            new(1, 1, 10, new TimeOnly(8, 0), 60),
            new(1, 2, 20, new TimeOnly(9, 15), 60),
        ];

        (await service.EvaluateAsync(items, null, TransportMode.Car, CancellationToken.None))
            .Should().ContainSingle().Which.Reason.Should().Be(TourWarningReasons.RouteProviderUnavailable);
        (await service.EvaluateAsync(items, null, TransportMode.Car, CancellationToken.None))
            .Should().ContainSingle().Which.ShortfallMinutes.Should().Be(105);
        provider.CallCount.Should().Be(2);
    }

    [Fact]
    public async Task EvaluateAsync_MalformedProviderMatrix_RemainsUnverifiableAndIsNotCached()
    {
        await using var db = TestDbContext.Create();
        await SeedTwoActivePoisAsync(db, 10, "A", 16.068m, 108.224m, 20, "B", 16.059m, 108.246m);
        int attempt = 0;
        var provider = new CountingRouteDurationProvider((_, _, _) =>
            Task.FromResult(++attempt == 1
                ? RouteDurationMatrix.Create(new[,] { { 0 } })
                : RouteDurationMatrix.Create(new[,] { { 0, 120 }, { 120, 0 } })));
        var service = new TourItineraryWarningService(db, provider, new InMemoryTestRouteCache());
        TourItineraryItemFact[] items =
        [
            new(1, 1, 10, new TimeOnly(8, 0), 60),
            new(1, 2, 20, new TimeOnly(9, 15), 60),
        ];

        var malformed = await service.EvaluateAsync(items, null, TransportMode.Car, CancellationToken.None);
        var recovered = await service.EvaluateAsync(items, null, TransportMode.Car, CancellationToken.None);

        malformed.Should().ContainSingle().Which.Reason.Should().Be(TourWarningReasons.RouteProviderUnavailable);
        recovered.Should().ContainSingle().Which.ShortfallMinutes.Should().Be(105);
        provider.CallCount.Should().Be(2);
    }

    [Fact]
    public async Task EvaluateAsync_PrefersActiveCatalogRouteOverMapbox_AndRespectsDirection()
    {
        await using var db = TestDbContext.Create();
        var (poiA, poiB) = await SeedTwoActivePoisAsync(db, 10, "Han Market", 16.068m, 108.224m, 20, "My Khe", 16.059m, 108.246m);
        db.RouteSegments.Add(RouteSegment.Create(poiA, poiB, 3.5m, 35, TransportMode.Car, null, 1, Guid.NewGuid(), DateTimeOffset.UtcNow));
        db.RouteSegments.Add(RouteSegment.Create(poiB, poiA, 4.0m, 55, TransportMode.Car, null, 1, Guid.NewGuid(), DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();

        var provider = new CountingRouteDurationProvider((_, _, _) =>
            Task.FromResult(RouteDurationMatrix.Create(new[,] { { 0, 99 }, { 99, 0 } })));
        var service = new TourItineraryWarningService(db, provider);

        // Case 7 & 9: A -> B uses Catalog 35m (20m available -> shortfall 15); B -> A uses Catalog 55m (20m available -> shortfall 35).
        var forward = await service.EvaluateAsync(
            [
                new TourItineraryItemFact(1, 1, 10, new TimeOnly(8, 0), 60),
                new TourItineraryItemFact(1, 2, 20, new TimeOnly(9, 20), 60),
            ],
            null,
            TransportMode.Car,
            CancellationToken.None);
        var reverse = await service.EvaluateAsync(
            [
                new TourItineraryItemFact(1, 1, 20, new TimeOnly(8, 0), 60),
                new TourItineraryItemFact(1, 2, 10, new TimeOnly(9, 20), 60),
            ],
            null,
            TransportMode.Car,
            CancellationToken.None);

        provider.CallCount.Should().Be(0, "Active catalog segments satisfy both legs without calling fallback provider");
        forward.Should().ContainSingle(w => w.Code == TourItineraryWarningCodes.InsufficientTravelTime)
            .Which.ShortfallMinutes.Should().Be(15);
        reverse.Should().ContainSingle(w => w.Code == TourItineraryWarningCodes.InsufficientTravelTime)
            .Which.ShortfallMinutes.Should().Be(35);
    }

    [Fact]
    public async Task EvaluateAsync_PublicTransitWithoutCatalogSegment_ReportsUnverifiableWithoutCallingDrivingFallback()
    {
        await using var db = TestDbContext.Create();
        await SeedTwoActivePoisAsync(db, 10, "A", 16.068m, 108.224m, 20, "B", 16.059m, 108.246m);
        var provider = new CountingRouteDurationProvider((_, _, _) =>
            throw new InvalidOperationException("Mapbox must never be called for PublicTransit."));
        var service = new TourItineraryWarningService(db, provider);

        // Case 11
        var warnings = await service.EvaluateAsync(
            [
                new TourItineraryItemFact(1, 1, 10, new TimeOnly(8, 0), 60),
                new TourItineraryItemFact(1, 2, 20, new TimeOnly(9, 30), 60),
            ],
            null,
            TransportMode.PublicTransit,
            CancellationToken.None);

        provider.CallCount.Should().Be(0);
        var warning = warnings.Should().ContainSingle().Subject;
        warning.Code.Should().Be(TourItineraryWarningCodes.TravelTimeUnverifiable);
        warning.Reason.Should().Be(TourWarningReasons.PublicTransitRouteUnavailable);
        warning.TransportMode.Should().Be("PublicTransit");
    }

    [Fact]
    public async Task EvaluateAsync_MissingCatalogFallsBackToProvider_BatchesByMode_AndCachesRepeatedReads()
    {
        await using var db = TestDbContext.Create();
        await SeedTwoActivePoisAsync(db, 10, "A", 16.068m, 108.224m, 20, "B", 16.059m, 108.246m);
        var provider = new CountingRouteDurationProvider((_, mode, _) =>
        {
            int mins = mode == TransportMode.Walking ? 45 : 12;
            return Task.FromResult(RouteDurationMatrix.Create(new[,] { { 0, mins }, { mins, 0 } }));
        });
        var cache = new InMemoryTestRouteCache();
        var service = new TourItineraryWarningService(db, provider, cache);

        var items = new[]
        {
            new TourItineraryItemFact(1, 1, 10, new TimeOnly(8, 0), 60),
            new TourItineraryItemFact(1, 2, 20, new TimeOnly(9, 20), 60),
        };

        // Case 10: first Walking call hits provider (45m needed vs 20m available -> shortfall 25m)
        var walk1 = await service.EvaluateAsync(items, null, TransportMode.Walking, CancellationToken.None);
        // Repeated read hits cache (no second provider call)
        var walk2 = await service.EvaluateAsync(items, null, TransportMode.Walking, CancellationToken.None);
        // Case 8: switching mode to Car invalidates cache key and uses Car duration (12m <= 20m -> feasible)
        var car = await service.EvaluateAsync(items, null, TransportMode.Car, CancellationToken.None);

        provider.CallCount.Should().Be(2);
        walk1.Should().ContainSingle().Which.ShortfallMinutes.Should().Be(25);
        walk2.Should().ContainSingle().Which.ShortfallMinutes.Should().Be(25);
        car.Should().BeEmpty();
    }

    [Fact]
    public async Task EvaluateAsync_ProviderTimeoutOrFailure_NeverCachesError_AndEmitsUnverifiableWarning()
    {
        await using var db = TestDbContext.Create();
        await SeedTwoActivePoisAsync(db, 10, "A", 16.068m, 108.224m, 20, "B", 16.059m, 108.246m);
        int call = 0;
        var provider = new CountingRouteDurationProvider((_, _, _) =>
        {
            call++;
            if (call == 1)
            {
                throw new RouteDurationProviderException("Mapbox", RouteDurationProviderFailureKind.Timeout, "Timed out", new TimeoutException("Timed out"));
            }

            return Task.FromResult(RouteDurationMatrix.Create(new[,] { { 0, 40 }, { 40, 0 } }));
        });
        var cache = new InMemoryTestRouteCache();
        var service = new TourItineraryWarningService(db, provider, cache);

        var items = new[]
        {
            new TourItineraryItemFact(1, 1, 10, new TimeOnly(8, 0), 60),
            new TourItineraryItemFact(1, 2, 20, new TimeOnly(9, 10), 60),
        };

        // Case 13: provider timeout -> unverifiable (never falsely feasible)
        var duringOutage = await service.EvaluateAsync(items, null, TransportMode.Car, CancellationToken.None);
        // Retry succeeds because transient failures are never cached
        var afterRecovery = await service.EvaluateAsync(items, null, TransportMode.Car, CancellationToken.None);

        duringOutage.Should().ContainSingle(w => w.Code == TourItineraryWarningCodes.TravelTimeUnverifiable)
            .Which.Reason.Should().Be(TourWarningReasons.RouteProviderUnavailable);
        afterRecovery.Should().ContainSingle(w => w.Code == TourItineraryWarningCodes.InsufficientTravelTime)
            .Which.ShortfallMinutes.Should().Be(30);
    }

    [Fact]
    public async Task EvaluateAsync_PoiMissingCoordinates_AndSameCoordinates_HandledTruthfully()
    {
        await using var db = TestDbContext.Create();
        await SeedTwoActivePoisAsync(db, 10, "NoCoord", 0m, 0m, 20, "HasCoord", 16.059m, 108.246m);
        await SeedPoiAsync(db, 30, "SameA", 16.100m, 108.100m);
        await SeedPoiAsync(db, 40, "SameB", 16.100m, 108.100m);

        var service = new TourItineraryWarningService(db);

        var missingCoord = await service.EvaluateAsync(
            [
                new TourItineraryItemFact(1, 1, 10, new TimeOnly(8, 0), 60),
                new TourItineraryItemFact(1, 2, 20, new TimeOnly(9, 30), 60),
            ],
            null,
            TransportMode.Car,
            CancellationToken.None);
        var sameCoord = await service.EvaluateAsync(
            [
                new TourItineraryItemFact(1, 1, 30, new TimeOnly(8, 0), 60),
                new TourItineraryItemFact(1, 2, 40, new TimeOnly(9, 0), 60),
            ],
            null,
            TransportMode.Car,
            CancellationToken.None);

        missingCoord.Should().ContainSingle()
            .Which.Reason.Should().Be(TourWarningReasons.MissingPoiCoordinates);
        sameCoord.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateUpdateGetAndPreview_ReturnConsistentWarnings_AndKeepDraftSaveOnProviderFailure()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedApprovedOperatorAsync(db, 7);
        var other = await SeedApprovedOperatorAsync(db, 8);
        await TourAuthoringTestData.SeedReferenceDataAsync(db);
        await SeedTwoActivePoisAsync(db, 10, "A", 16.068m, 108.224m, 20, "B", 16.059m, 108.246m);

        var clock = new FakeDateTimeProvider { UtcNow = new DateTimeOffset(2026, 10, 15, 0, 0, 0, TimeSpan.Zero) };
        bool failProvider = true;
        var provider = new CountingRouteDurationProvider((_, _, _) =>
        {
            if (failProvider)
            {
                throw new RouteDurationProviderException("Mapbox", RouteDurationProviderFailureKind.Unavailable, "429", new HttpRequestException("429"));
            }
            return Task.FromResult(RouteDurationMatrix.Create(new[,] { { 0, 120 }, { 120, 0 } }));
        });
        var warningService = new TourItineraryWarningService(db, provider);
        var ownerUser = new FakeCurrentUserService { UserId = actor.Id };
        var createHandler = new CreateTourPackageCommandHandler(db, ownerUser, clock, warningService);
        var updateHandler = new UpdateTourDraftCommandHandler(db, ownerUser, clock, warningService);
        var getHandler = new GetOperatorTourQueryHandler(db, ownerUser, clock, warningService);
        var previewHandler = new EvaluateTourItineraryWarningsCommandHandler(db, ownerUser, warningService);

        // Case 13 & 17: provider fails during Create -> Draft still saves and returns unverifiable warning.
        var createCmd = new CreateTourPackageCommand(
            "Da Nang Coastal", "Coastal sightseeing", null, 1_500_000m, 1,
            [TourAuthoringTestData.DestinationId], TourAuthoringTestData.PolicyTemplateId,
            null, null,
            [
                new CreateTourItineraryItemRequest(1, 1, 10, new TimeOnly(8, 0), 60, null),
                new CreateTourItineraryItemRequest(1, 2, 20, new TimeOnly(9, 15), 60, null),
            ],
            [new CreateTourScheduleRequest(clock.UtcNow.AddDays(3), clock.UtcNow.AddDays(3).AddHours(8), "Gate", 20)],
            Guid.NewGuid(),
            TransportMode: TransportMode.Car);

        var created = await createHandler.Handle(createCmd, CancellationToken.None);
        created.IsSuccess.Should().BeTrue();
        created.Value.Warnings.Should().Contain(w => w.Code == TourItineraryWarningCodes.TravelTimeUnverifiable
            && w.Reason == TourWarningReasons.RouteProviderUnavailable);

        // Provider recovers -> GET & Preview report 105m shortfall; Update removes warning when fixed.
        failProvider = false;
        var fetched = await getHandler.Handle(new GetOperatorTourQuery(created.Value.TourId), CancellationToken.None);
        var previewed = await previewHandler.Handle(new EvaluateTourItineraryWarningsCommand(
            [
                new EvaluateTourItineraryStopRequest(1, 1, 10, new TimeOnly(8, 0), 60),
                new EvaluateTourItineraryStopRequest(1, 2, 20, new TimeOnly(9, 15), 60),
            ],
            TransportMode.Car,
            null,
            null,
            1), CancellationToken.None);

        fetched.Value.Warnings.Should().Contain(w => w.Code == TourItineraryWarningCodes.InsufficientTravelTime && w.ShortfallMinutes == 105);
        previewed.Value.Warnings.Should().Contain(w => w.Code == TourItineraryWarningCodes.InsufficientTravelTime && w.ShortfallMinutes == 105);

        // Case 14: adjusting time to 11:00 clears warning on Update & Get (no stale/orphaned warning)
        var updated = await updateHandler.Handle(new UpdateTourDraftCommand(
            created.Value.TourId,
            "Da Nang Coastal", "Coastal sightseeing", null, 1_500_000m, 1,
            [TourAuthoringTestData.DestinationId], TourAuthoringTestData.PolicyTemplateId,
            null, null,
            [
                new CreateTourItineraryItemRequest(1, 1, 10, new TimeOnly(8, 0), 60, null),
                new CreateTourItineraryItemRequest(1, 2, 20, new TimeOnly(11, 0), 60, null),
            ],
            [new CreateTourScheduleRequest(clock.UtcNow.AddDays(3), clock.UtcNow.AddDays(3).AddHours(8), "Gate", 20)],
            TransportMode: TransportMode.Car), CancellationToken.None);

        updated.IsSuccess.Should().BeTrue();
        updated.Value.Warnings.Should().NotContain(w => w.Code == TourItineraryWarningCodes.InsufficientTravelTime);

        // Case 19: another operator cannot read or update this tour
        var otherUser = new FakeCurrentUserService { UserId = other.Id };
        var otherGet = await new GetOperatorTourQueryHandler(db, otherUser, clock, warningService)
            .Handle(new GetOperatorTourQuery(created.Value.TourId), CancellationToken.None);
        otherGet.IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateWithLegsAsync_ReturnsResolvedLegDurationAndIdleMinutesEvenWithoutWarnings()
    {
        await using var db = TestDbContext.Create();
        await SeedTwoActivePoisAsync(db, 10, "Chợ Hàn", 16.068m, 108.224m, 20, "Mỹ Khê", 16.059m, 108.246m);
        var provider = new CountingRouteDurationProvider((_, _, _) =>
            Task.FromResult(RouteDurationMatrix.Create(new[,] { { 0, 15 }, { 15, 0 } })));
        var service = new TourItineraryWarningService(db, provider);

        // Stop 1: 08:00-08:10 (stay 10m), Stop 2: 09:00-10:00 -> 50m available, 15m travel -> 0 warnings, 35m idle
        var result = await service.EvaluateWithLegsAsync(
            [
                new TourItineraryItemFact(1, 1, 10, new TimeOnly(8, 0), 10),
                new TourItineraryItemFact(1, 2, 20, new TimeOnly(9, 0), 60),
            ],
            null,
            TransportMode.Car,
            CancellationToken.None);

        result.Warnings.Should().BeEmpty();
        var leg = result.Legs.Should().ContainSingle().Subject;
        leg.DayNo.Should().Be(1);
        leg.FromSequenceNo.Should().Be(1);
        leg.ToSequenceNo.Should().Be(2);
        leg.FromPoiName.Should().Be("Chợ Hàn");
        leg.ToPoiName.Should().Be("Mỹ Khê");
        leg.TransportMode.Should().Be("Car");
        leg.Status.Should().Be(nameof(TourLegResolutionStatus.Resolved));
        leg.TravelMinutes.Should().Be(15);
        leg.AvailableMinutes.Should().Be(50);
        leg.IdleMinutes.Should().Be(35);
        leg.DurationSource.Should().Be(TourWarningDurationSources.Mapbox);
        leg.Reason.Should().BeNull();
    }

    [Fact]
    public async Task EvaluateWithLegsAsync_MissingTransportMode_ReturnsUnverifiableLegWithReason()
    {
        await using var db = TestDbContext.Create();
        await SeedTwoActivePoisAsync(db, 10, "A", 16.068m, 108.224m, 20, "B", 16.059m, 108.246m);
        var service = new TourItineraryWarningService(db);

        var result = await service.EvaluateWithLegsAsync(
            [
                new TourItineraryItemFact(1, 1, 10, new TimeOnly(8, 0), 10),
                new TourItineraryItemFact(1, 2, 20, new TimeOnly(9, 0), 60),
            ],
            null,
            tourTransportMode: null,
            CancellationToken.None);

        var leg = result.Legs.Should().ContainSingle().Subject;
        leg.Status.Should().Be(nameof(TourLegResolutionStatus.Unverifiable));
        leg.TravelMinutes.Should().BeNull();
        leg.AvailableMinutes.Should().Be(50);
        leg.Reason.Should().Be(TourWarningReasons.MissingTransportMode);
    }

    [Fact]
    public async Task PreviewCommandHandler_ReturnsResolvedLegsAlongsideWarnings()
    {
        await using var db = TestDbContext.Create();
        var actor = await SeedApprovedOperatorAsync(db, 17);
        var (poiA, poiB) = await SeedTwoActivePoisAsync(db, 10, "Han Market", 16.068m, 108.224m, 20, "My Khe", 16.059m, 108.246m);
        db.RouteSegments.Add(RouteSegment.Create(poiA, poiB, 3.5m, 18, TransportMode.Car, null, 1, Guid.NewGuid(), DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();

        var service = new TourItineraryWarningService(db);
        var handler = new EvaluateTourItineraryWarningsCommandHandler(
            db,
            new FakeCurrentUserService { UserId = actor.Id },
            service);

        var response = await handler.Handle(
            new EvaluateTourItineraryWarningsCommand(
                [
                    new EvaluateTourItineraryStopRequest(1, 1, 10, new TimeOnly(8, 0), 10),
                    new EvaluateTourItineraryStopRequest(1, 2, 20, new TimeOnly(9, 0), 60),
                ],
                TransportMode.Car,
                DurationDays: 1),
            CancellationToken.None);

        response.IsSuccess.Should().BeTrue();
        response.Value.Warnings.Should().BeEmpty();
        var leg = response.Value.Legs.Should().ContainSingle().Subject;
        leg.Status.Should().Be(nameof(TourLegResolutionStatus.Resolved));
        leg.TravelMinutes.Should().Be(18);
        leg.AvailableMinutes.Should().Be(50);
        leg.IdleMinutes.Should().Be(32);
        leg.DurationSource.Should().Be(TourWarningDurationSources.Catalog);
    }

    private sealed class CountingRouteDurationProvider(
        Func<IReadOnlyList<RoutePoint>, TransportMode, CancellationToken, Task<RouteDurationMatrix>> execute) : IRouteDurationProvider
    {
        public int CallCount { get; private set; }

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return execute(points, transportMode, cancellationToken);
        }
    }

    private sealed class InMemoryTestRouteCache : ITourRouteDurationCache
    {
        private readonly Dictionary<TourRouteDurationCacheKey, CachedTourRouteDuration> _entries = [];

        public bool TryGet(TourRouteDurationCacheKey key, out CachedTourRouteDuration value) =>
            _entries.TryGetValue(key, out value);

        public void Set(TourRouteDurationCacheKey key, CachedTourRouteDuration value) =>
            _entries[key] = value;
    }

    private static async Task<(PointOfInterest A, PointOfInterest B)> SeedTwoActivePoisAsync(
        TestDbContext db,
        long idA, string nameA, decimal latA, decimal lngA,
        long idB, string nameB, decimal latB, decimal lngB)
    {
        var a = await SeedPoiAsync(db, idA, nameA, latA, lngA);
        var b = await SeedPoiAsync(db, idB, nameB, latB, lngB);
        return (a, b);
    }

    private static async Task<PointOfInterest> SeedPoiAsync(
        TestDbContext db, long id, string name, decimal lat, decimal lng)
    {
        var poi = (PointOfInterest)Activator.CreateInstance(typeof(PointOfInterest), nonPublic: true)!;
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Id))!.SetValue(poi, id);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Name))!.SetValue(poi, name);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Latitude))!.SetValue(poi, lat);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Longitude))!.SetValue(poi, lng);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Status))!.SetValue(poi, PointOfInterestStatus.Active);
        db.PointsOfInterest.Add(poi);
        await db.SaveChangesAsync();
        return poi;
    }

    private static async Task<User> SeedApprovedOperatorAsync(TestDbContext db, long id)
    {
        var user = new User { Id = id, Email = $"{id}@test.local", FullName = "Operator", Role = UserRole.TourOperator, Status = AccountStatus.Active };
        db.Users.Add(user);
        db.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = id,
            User = user,
            CompanyName = "Tour Co",
            TaxCode = $"Tax{id}",
            BusinessLicenseNo = $"Lic{id}",
            ApprovalStatus = OperatorApprovalStatus.Approved,
        });
        await db.SaveChangesAsync();
        return user;
    }
}