using FluentAssertions;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.Suggestions;
using TripMate.Application.Features.PointsOfInterest.ExternalReviews;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class GetItinerarySuggestionsQueryHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);
    private const decimal StartLatitude = 16.0471m;
    private const decimal StartLongitude = 108.2068m;

    [Fact]
    public async Task Handle_WithFillKind_ReturnsSpareMinutesAndDiversityCappedCorridorSuggestions()
    {
        await using var dbContext = TestDbContext.Create();
        var temple1 = await AddPoiAsync(dbContext, "Danh lam & Di sản", "Chùa Linh Ứng", StartLatitude, StartLongitude, 30);
        var beach1 = await AddPoiAsync(dbContext, "Bãi biển", "Bãi Tắm Tân Trà", 16.0475m, 108.2070m, 45);
        var beach2 = await AddPoiAsync(dbContext, "Bãi biển", "Bãi biển Non Nước", 16.0476m, 108.2071m, 45);
        var nature = await AddPoiAsync(dbContext, "Thiên nhiên", "Công viên Biển Đông", 16.0477m, 108.2072m, 45);
        var request = SchedulingRequest.Create(
            42, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), Now.AddHours(1),
            "Asia/Ho_Chi_Minh", StartLatitude, StartLongitude, StartLatitude, StartLongitude, null, true, 300,
            TransportMode.Motorbike, 10m, 800_000m, $"[{temple1.Id}]", RestPreference.None, Now.AddHours(-12));
        var ownerId = Guid.NewGuid();
        request.ClaimGeneration(ownerId, Now.AddHours(-11), Now.AddHours(-12));
        request.CompleteGeneration(ownerId, Now.AddHours(-12));
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();

        var draft = Itinerary.CreateCspGenerated(request, "Draft trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(50), 1);
        draft.AddItem(ItineraryItem.CreateVisit(1, temple1.Id, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(40), true, null, "Chosen"));
        dbContext.Itineraries.Add(draft);
        await dbContext.SaveChangesAsync();

        var versionService = new ItineraryVersionService(
            dbContext,
            new FixedRouteDurationProvider(),
            new SchedulingGenerationOptions { TransitionBufferMinutes = 0, FinalReturnBufferMinutes = 0 });
        var handler = new GetItinerarySuggestionsQueryHandler(
            dbContext,
            new ItineraryAccessService(dbContext),
            versionService,
            new DisabledTripadvisorClient());

        var result = await handler.Handle(
            new GetItinerarySuggestionsQuery(draft.Id, request.TravelerUserId, GetItinerarySuggestionsQuery.KindFill, null, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Kind.Should().Be(GetItinerarySuggestionsQuery.KindFill);
        result.Value.SpareMinutes.Should().Be(250);
        result.Value.Items.Should().NotBeEmpty();
        result.Value.Items.Select(item => item.PoiId).Count(id => id == beach1.Id || id == beach2.Id).Should().Be(1);
        result.Value.Items.Select(item => item.PoiId).Should().Contain(nature.Id);
        result.Value.Items.Should().OnlyContain(item => item.InsertIndex.HasValue && item.StayDurationMinutes == 45);
        result.Value.TravelPace.Should().Be(nameof(TravelerPace.Moderate));
        result.Value.PaceStopCount.Should().Be(1);
        result.Value.PaceStopLimit.Should().Be(5);
    }

    /// <summary>Once the traveler answered the spare-time prompt, no place is offered, on any device.</summary>
    [Fact]
    public async Task Handle_WithFillKind_WhenThePromptIsClosed_OffersNoPlaceButKeepsTheSpareTime()
    {
        await using var dbContext = TestDbContext.Create();
        var temple = await AddPoiAsync(dbContext, "Danh lam & Di sản", "Chùa Linh Ứng", StartLatitude, StartLongitude, 30);
        _ = await AddPoiAsync(dbContext, "Thiên nhiên", "Công viên Biển Đông", 16.0477m, 108.2072m, 45);
        var request = SchedulingRequest.Create(
            42, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), Now.AddHours(1),
            "Asia/Ho_Chi_Minh", StartLatitude, StartLongitude, StartLatitude, StartLongitude, null, true, 300,
            TransportMode.Motorbike, 10m, 800_000m, $"[{temple.Id}]", RestPreference.None, Now.AddHours(-12));
        var ownerId = Guid.NewGuid();
        request.ClaimGeneration(ownerId, Now.AddHours(-11), Now.AddHours(-12));
        request.CompleteGeneration(ownerId, Now.AddHours(-12));
        request.CloseFillPrompt();
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();

        var draft = Itinerary.CreateCspGenerated(request, "Draft trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(50), 1);
        draft.AddItem(ItineraryItem.CreateVisit(1, temple.Id, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(40), true, null, "Chosen"));
        dbContext.Itineraries.Add(draft);
        await dbContext.SaveChangesAsync();

        var handler = new GetItinerarySuggestionsQueryHandler(
            dbContext,
            new ItineraryAccessService(dbContext),
            new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider(),
                new SchedulingGenerationOptions { TransitionBufferMinutes = 0, FinalReturnBufferMinutes = 0 }),
            new DisabledTripadvisorClient());

        var result = await handler.Handle(
            new GetItinerarySuggestionsQuery(draft.Id, request.TravelerUserId, GetItinerarySuggestionsQuery.KindFill, null, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Should().BeEmpty();
        result.Value.SpareMinutes.Should().Be(250);
        result.Value.PaceStopCount.Should().Be(1);
    }

    /// <summary>Food stops do not count toward the pace's places per day, the same rule the planner applies.</summary>
    [Fact]
    public async Task Handle_WithFillKind_CountsOnlySightseeingStopsTowardThePace()
    {
        await using var dbContext = TestDbContext.Create();
        var temple = await AddPoiAsync(dbContext, "Danh lam & Di sản", "Chùa Linh Ứng", StartLatitude, StartLongitude, 30);
        var restaurant = await AddPoiAsync(dbContext, "Ẩm thực", "Bếp Hên", 16.0474m, 108.2069m, 30);
        var request = SchedulingRequest.Create(
            42, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), Now.AddHours(1),
            "Asia/Ho_Chi_Minh", StartLatitude, StartLongitude, StartLatitude, StartLongitude, null, true, 300,
            TransportMode.Motorbike, 10m, 800_000m, $"[{temple.Id},{restaurant.Id}]", RestPreference.None, Now.AddHours(-12));
        var ownerId = Guid.NewGuid();
        request.ClaimGeneration(ownerId, Now.AddHours(-11), Now.AddHours(-12));
        request.CompleteGeneration(ownerId, Now.AddHours(-12));
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();

        var draft = Itinerary.CreateCspGenerated(request, "Draft trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(90), 1);
        draft.AddItem(ItineraryItem.CreateVisit(1, temple.Id, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(40), true, null, "Chosen"));
        draft.AddItem(ItineraryItem.CreateVisit(2, restaurant.Id, request.StartAtUtc.AddMinutes(50), request.StartAtUtc.AddMinutes(80), true, null, "Chosen"));
        dbContext.Itineraries.Add(draft);
        await dbContext.SaveChangesAsync();

        var handler = new GetItinerarySuggestionsQueryHandler(
            dbContext,
            new ItineraryAccessService(dbContext),
            new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider(),
                new SchedulingGenerationOptions { TransitionBufferMinutes = 0, FinalReturnBufferMinutes = 0 }),
            new DisabledTripadvisorClient());

        var result = await handler.Handle(
            new GetItinerarySuggestionsQuery(draft.Id, request.TravelerUserId, GetItinerarySuggestionsQuery.KindFill, null, null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.PaceStopCount.Should().Be(1);
        result.Value.PaceStopLimit.Should().Be(5);
    }

    /// <summary>
    /// A university the traveler added by hand stays in the plan, but neither a swap for it nor spare-time fill ever
    /// offers a non-sightseeing place (another university, a station, a hospital).
    /// </summary>
    [Fact]
    public async Task Handle_NeverSuggestsNonSightseeingPlaces()
    {
        await using var dbContext = TestDbContext.Create();
        var temple = await AddPoiAsync(dbContext, "Danh lam & Di sản", "Chùa Linh Ứng", StartLatitude, StartLongitude, 30);
        var chosenUniversity = await AddPoiAsync(dbContext, "Giáo dục", "Đại học Bách khoa", 16.0473m, 108.2069m, 30);
        var otherUniversity = await AddPoiAsync(dbContext, "Giáo dục", "Đại học Kinh tế", 16.0474m, 108.2069m, 30);
        var station = await AddPoiAsync(dbContext, "Giao thông", "Ga Đà Nẵng", 16.0474m, 108.2070m, 30);
        var hospital = await AddPoiAsync(dbContext, "Y tế", "Bệnh viện C", 16.0475m, 108.2070m, 30);
        var museum = await AddPoiAsync(dbContext, "Bảo tàng", "Bảo tàng Chăm", 16.0478m, 108.2073m, 45);
        var request = SchedulingRequest.Create(
            42, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), Now.AddHours(1),
            "Asia/Ho_Chi_Minh", StartLatitude, StartLongitude, StartLatitude, StartLongitude, null, true, 300,
            TransportMode.Motorbike, 10m, 800_000m, $"[{temple.Id},{chosenUniversity.Id}]", RestPreference.None, Now.AddHours(-12));
        var ownerId = Guid.NewGuid();
        request.ClaimGeneration(ownerId, Now.AddHours(-11), Now.AddHours(-12));
        request.CompleteGeneration(ownerId, Now.AddHours(-12));
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();

        var draft = Itinerary.CreateCspGenerated(request, "Draft trip", request.StartAtUtc, request.StartAtUtc.AddMinutes(90), 1);
        draft.AddItem(ItineraryItem.CreateVisit(1, temple.Id, request.StartAtUtc.AddMinutes(10), request.StartAtUtc.AddMinutes(40), true, null, "Chosen"));
        draft.AddItem(ItineraryItem.CreateVisit(2, chosenUniversity.Id, request.StartAtUtc.AddMinutes(50), request.StartAtUtc.AddMinutes(80), true, null, "Chosen"));
        dbContext.Itineraries.Add(draft);
        await dbContext.SaveChangesAsync();
        var universityItemId = draft.Items.Single(item => item.PointOfInterestId == chosenUniversity.Id).Id;

        var handler = new GetItinerarySuggestionsQueryHandler(
            dbContext,
            new ItineraryAccessService(dbContext),
            new ItineraryVersionService(
                dbContext,
                new FixedRouteDurationProvider(),
                new SchedulingGenerationOptions { TransitionBufferMinutes = 0, FinalReturnBufferMinutes = 0 }),
            new DisabledTripadvisorClient());
        long[] nonSightseeing = [otherUniversity.Id, station.Id, hospital.Id];

        var replace = await handler.Handle(
            new GetItinerarySuggestionsQuery(draft.Id, request.TravelerUserId, GetItinerarySuggestionsQuery.KindReplace, null, universityItemId),
            CancellationToken.None);
        var fill = await handler.Handle(
            new GetItinerarySuggestionsQuery(draft.Id, request.TravelerUserId, GetItinerarySuggestionsQuery.KindFill, null, null),
            CancellationToken.None);

        replace.IsSuccess.Should().BeTrue(replace.ErrorMessage);
        replace.Value.Items.Select(item => item.PoiId).Should().Contain(museum.Id).And.NotContain(nonSightseeing);
        fill.IsSuccess.Should().BeTrue(fill.ErrorMessage);
        fill.Value.Items.Select(item => item.PoiId).Should().Contain(museum.Id).And.NotContain(nonSightseeing);
    }

    private static async Task<PointOfInterest> AddPoiAsync(
        TestDbContext dbContext,
        string categoryName,
        string poiName,
        decimal latitude,
        decimal longitude,
        int visitMinutes)
    {
        var poi = PointOfInterest.Create(
            PoiCategory.Create(categoryName, null), poiName, latitude, longitude, 1, Now,
            averageVisitDurationMinutes: visitMinutes);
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

    private sealed class DisabledTripadvisorClient : ITripadvisorClient
    {
        public bool IsEnabled => false;

        public Task<IReadOnlyDictionary<long, TripadvisorRating>> GetRatingsAsync(
            IReadOnlyCollection<long> locationIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<long, TripadvisorRating>>(new Dictionary<long, TripadvisorRating>());

        public Task<IReadOnlyList<ExternalReviewDto>> GetReviewsAsync(
            long locationId,
            int limit,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalReviewDto>>([]);
    }
}