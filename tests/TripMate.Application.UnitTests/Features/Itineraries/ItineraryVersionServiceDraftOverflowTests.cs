using FluentAssertions;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

/// <summary>UC-10 draft overflow: typed stays (5.3) and filling spare time with "New" places (5.4, 5.5).</summary>
public sealed class ItineraryVersionServiceDraftOverflowTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);

    // Zero buffers and 10-minute legs make every plan easy to count.
    private static readonly SchedulingGenerationOptions NoBufferOptions =
        new() { TransitionBufferMinutes = 0, FinalReturnBufferMinutes = 0 };

    // The start of every test trip; places this close lie along any leg.
    private const decimal StartLatitude = 16.0471m;
    private const decimal StartLongitude = 108.2068m;

    [Fact]
    public async Task CreateAdjustedVersion_TypedStay_IsUsedAndMarkedCustom()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var bridge = await AddPoiAsync(dbContext, "Culture", "Dragon Bridge", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (bridge.Id, 60, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 45), new ItineraryStop(bridge.Id)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var museumItem = Visit(result.Value, museum.Id);
        museumItem.StayDurationMinutes.Should().Be(45);
        museumItem.IsStayCustom.Should().BeTrue();
        Visit(result.Value, bridge.Id).IsStayCustom.Should().BeFalse();
    }

    [Fact]
    public async Task CreateAdjustedVersion_TypedStay_IsNeverCompressedAndTheTripRunsLonger()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 120);
        var pagoda = await AddPoiAsync(dbContext, "Culture", "Linh Ung Pagoda", 16.0475m, 108.2069m, visitMinutes: 90);
        var request = await AddRequestAsync(dbContext, availableMinutes: 180);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 120, false));

        // 300 + 90 + 3 legs = 420 minutes; only the pagoda may be compressed (to 68), so the trip runs 398 minutes.
        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 300), new ItineraryStop(pagoda.Id)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, museum.Id).StayDurationMinutes.Should().Be(300);
        result.Value.ValidToUtc.Should().BeAfter(request.StartAtUtc.AddMinutes(180));
    }

    [Fact]
    public async Task CreateAdjustedVersion_ExtendsPastSixteenHoursUpToMidnight()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", openUntil: new TimeOnly(23, 59));
        // Starts at 06:00 local: midnight is 18 hours away.
        var request = await AddRequestAsync(dbContext, availableMinutes: 480, startAtUtc: new DateTimeOffset(2026, 10, 19, 23, 0, 0, TimeSpan.Zero));
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 600)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, museum.Id).StayDurationMinutes.Should().Be(600);
    }

    [Fact]
    public async Task CreateAdjustedVersion_AfterAShorterStay_FillsSpareTimeWithAPlaceAlongTheRoute()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 240);
        var nearby = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var farAway = await AddPoiAsync(dbContext, "Nature", "Far Island", 16.2000m, 108.5000m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 300);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 45)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, nearby.Id).AddedByFill.Should().BeTrue();
        Visit(result.Value, museum.Id).AddedByFill.Should().BeFalse();
        result.Value.Items.Should().NotContain(item => item.PointOfInterestId == farAway.Id);
        result.Value.ValidToUtc.Should().BeOnOrBefore(request.StartAtUtc.AddMinutes(300));
    }

    [Fact]
    public async Task CreateAdjustedVersion_WithoutFreedTime_AddsNothing()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var nearby = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Should().NotContain(item => item.PointOfInterestId == nearby.Id);
    }

    [Fact]
    public async Task CreateAdjustedVersion_RemovingANewPlace_DismissesItAndDoesNotRefill()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var added = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var other = await AddPoiAsync(dbContext, "Nature", "Han Market Square", 16.0478m, 108.2069m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (added.Id, 60, true));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id)], CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        request.FillDismissedPoiIds().Should().Equal(added.Id);
        result.Value.Items.Should().NotContain(item => item.PointOfInterestId == added.Id || item.PointOfInterestId == other.Id);
    }

    [Fact]
    public async Task CreateAdjustedVersion_ADismissedPlaceIsNeverAddedAgain()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 240);
        var dismissed = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var other = await AddPoiAsync(dbContext, "Nature", "Han Market Square", 16.0478m, 108.2069m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 300);
        request.DismissFillPois([dismissed.Id]);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240, false));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 45)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Should().NotContain(item => item.PointOfInterestId == dismissed.Id);
        Visit(result.Value, other.Id).AddedByFill.Should().BeTrue();
    }

    [Fact]
    public async Task CreateAdjustedVersion_FillsWithThePlaceThatMatchesTheTravelersInterestsFirst()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Nature", "Son Tra Viewpoint", visitMinutes: 240);
        var bar = await AddPoiAsync(dbContext, "Nightlife", "Sky Bar", 16.0480m, 108.2070m);
        var pagoda = await AddPoiAsync(dbContext, "Culture", "Linh Ung Pagoda", 16.0478m, 108.2069m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 150);
        dbContext.TravelerProfiles.Add(TravelerProfile.Create(request.TravelerUserId, "[\"culture\"]", Now));
        await dbContext.SaveChangesAsync();
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240, false));

        // 30 + 2 legs = 50 minutes leaves 100; one more place (60 + 1 leg) fits, a second does not.
        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(museum.Id, StayMinutes: 30)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, pagoda.Id).AddedByFill.Should().BeTrue();
        result.Value.Items.Should().NotContain(item => item.PointOfInterestId == bar.Id);
    }

    [Fact]
    public async Task CreateAdjustedVersion_KeepsTheNewMarkOnAPlaceThatStays()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var added = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480);
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (added.Id, 60, true));

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateAdjustedVersionAsync(
                original,
                request,
                [new ItineraryStop(added.Id), new ItineraryStop(museum.Id)],
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Visit(result.Value, added.Id).AddedByFill.Should().BeTrue();
        Visit(result.Value, museum.Id).AddedByFill.Should().BeFalse();
    }

    [Fact]
    public async Task CreateRegeneratedVersion_KeepsATypedStay()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 120);
        var request = await AddRequestAsync(dbContext, availableMinutes: 480, mandatoryPoiIdsJson: $"[{museum.Id}]");
        var original = await AddItineraryAsync(dbContext, request, (museum.Id, 45, false));
        original.Items.Single().MarkOrigin(isStayCustom: true, addedByFill: false);
        await dbContext.SaveChangesAsync();
        _ = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);

        var result = await new ItineraryVersionService(dbContext, new FixedRouteDurationProvider(), NoBufferOptions)
            .CreateRegeneratedVersionAsync(original, request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var museumItem = Visit(result.Value, museum.Id);
        museumItem.StayDurationMinutes.Should().Be(45);
        museumItem.IsStayCustom.Should().BeTrue();
    }

    // UC-10 draft overflow (D8, acceptance 7): a draft that still returns late can be accepted.
    [Fact]
    public async Task Accept_ADraftThatReturnsLate_Succeeds()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
        var request = await AddRequestAsync(dbContext, availableMinutes: 120);
        var lateDraft = Itinerary.CreateCspGenerated(request, "Late", request.StartAtUtc, request.StartAtUtc.AddMinutes(330), 1);
        lateDraft.AddItem(ItineraryItem.CreateVisit(
            1, museum.Id, request.StartAtUtc.AddMinutes(15), request.StartAtUtc.AddMinutes(315), false, 60_000m, "Chosen"));
        dbContext.Itineraries.Add(lateDraft);
        await dbContext.SaveChangesAsync();

        var result = await new TripMate.Application.Features.Itineraries.Accept.AcceptItineraryCommandHandler(
                dbContext,
                new ItineraryAccessService(dbContext),
                new NoOpMutationLock(),
                new FakeDateTimeProvider { UtcNow = Now })
            .Handle(
                new TripMate.Application.Features.Itineraries.Accept.AcceptItineraryCommand(lateDraft.Id, request.TravelerUserId),
                CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(Itinerary.ActiveStatus);
        result.Value.Overflow!.LateMinutes.Should().Be(210);
    }

    [Fact]
    public void Overflow_ReportsLateMinutesAndChosenPlacesLeftOut()
    {
        var request = SchedulingRequest.Create(
            42, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), Now.AddHours(1),
            "Asia/Ho_Chi_Minh", StartLatitude, StartLongitude, StartLatitude, StartLongitude, null, true, 120,
            TransportMode.Motorbike, 10m, null, "[7,8]", RestPreference.None, Now);
        var onTime = Itinerary.CreateCspGenerated(request, "Trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(100), 1);
        onTime.AddItem(ItineraryItem.CreateVisit(
            1, 7, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(70), true, null, "Chosen"));
        var late = Itinerary.CreateCspGenerated(request, "Trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(150), 1);

        var onTimeOverflow = ItineraryOverflowDto.From(onTime, request);
        var lateOverflow = ItineraryOverflowDto.From(late, request);

        onTimeOverflow.LateMinutes.Should().Be(0);
        onTimeOverflow.WindowEndUtc.Should().Be(request.StartAtUtc.AddMinutes(120));
        onTimeOverflow.UnplacedPoiIds.Should().Equal(8);
        lateOverflow.LateMinutes.Should().Be(30);
        lateOverflow.UnplacedPoiIds.Should().Equal(7, 8);
    }

    [Theory]
    [InlineData(6, 0, 1080)]
    [InlineData(23, 30, 30)]
    public void MinutesUntilMidnight_CountsToTheEndOfTheLocalStartingDay(int hour, int minute, int expected)
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        var start = new DateTimeOffset(2026, 12, 12, hour, minute, 0, TimeSpan.FromHours(7));

        SpareTimeFill.MinutesUntilMidnight(start, timeZone).Should().Be(expected);
    }

    [Fact]
    public void CorridorTier_IsTheFirstLegThePlaceLiesAlong()
    {
        // A route going north (about 11 km per leg) and a place 1 km east of the second leg.
        RoutePoint[] route = [new(16.00m, 108.20m), new(16.10m, 108.20m), new(16.20m, 108.20m)];
        var besideSecondLeg = new RoutePoint(16.15m, 108.2094m);
        var farEast = new RoutePoint(16.15m, 108.30m);

        SpareTimeFill.CorridorTier(route, besideSecondLeg, 2d).Should().Be(1);
        SpareTimeFill.CorridorTier(route, farEast, 2d).Should().BeNull();
        SpareTimeFill.DistanceToSegmentKm(besideSecondLeg, route[1], route[2]).Should().BeApproximately(1d, 0.05d);
    }

    private sealed class NoOpMutationLock : IItineraryMutationLock
    {
        public Task AcquireAsync(long mutationResourceId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static ItineraryItem Visit(Itinerary itinerary, long poiId) =>
        itinerary.Items.Single(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId == poiId);

    private static async Task<SchedulingRequest> AddRequestAsync(
        TestDbContext dbContext,
        int availableMinutes,
        string mandatoryPoiIdsJson = "[]",
        DateTimeOffset? startAtUtc = null)
    {
        var request = SchedulingRequest.Create(
            42,
            Guid.NewGuid(),
            new string('a', SchedulingRequest.RequestHashLength),
            startAtUtc ?? Now.AddHours(1),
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
        params (long PoiId, int StayMinutes, bool AddedByFill)[] visits)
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
            item.MarkOrigin(isStayCustom: false, visits[index].AddedByFill);
            itinerary.AddItem(item);
            arrival = arrival.AddMinutes(visits[index].StayMinutes + 10);
        }

        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();
        return itinerary;
    }

    private static async Task<PointOfInterest> AddPoiAsync(
        TestDbContext dbContext,
        string categoryName,
        string poiName,
        decimal latitude = StartLatitude,
        decimal longitude = StartLongitude,
        int visitMinutes = 60,
        TimeOnly? openUntil = null)
    {
        var poi = PointOfInterest.Create(
            PoiCategory.Create(categoryName, null),
            poiName,
            latitude,
            longitude,
            1,
            Now,
            averageVisitDurationMinutes: visitMinutes);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/poi", Now);
        // Both trip days: Monday (a 06:00 start in UTC) and Tuesday.
        foreach (byte day in new byte[] { 1, 2 })
        {
            poi.AddOpeningHour(PoiOpeningHour.Create(day, new TimeOnly(5, 0), openUntil ?? new TimeOnly(20, 0), false));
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