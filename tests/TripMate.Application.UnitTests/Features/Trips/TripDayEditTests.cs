using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Itineraries.Accept;
using TripMate.Application.Features.Itineraries.AdjustItems;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.Regenerate;
using TripMate.Application.Features.Itineraries.Suggestions;
using TripMate.Application.Features.PointsOfInterest.ExternalReviews;
using TripMate.Application.Features.Trips.Common;
using TripMate.Application.Features.Trips.Create;
using TripMate.Application.Features.Trips.Get;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Trips;

public sealed class TripDayEditTests
{
    [Fact]
    public async Task Resolve_ForADayOfATrip_ReturnsTheTrip()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(4);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());

        var first = await ItineraryMutationLockResource.ResolveAsync(harness.DbContext, days[0].ItineraryId, default);
        var second = await ItineraryMutationLockResource.ResolveAsync(harness.DbContext, days[1].ItineraryId, default);

        first.Value.TripId.Should().Be(days[0].TripId);
        second.Value.TripId.Should().Be(days[0].TripId);
    }

    [Fact]
    public async Task Regenerate_OfATripDay_TakesTheTripLock()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(4);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());
        var mutationLock = new TripDays.RecordingLock();

        await RegenerateAsync(harness, days[0].ItineraryId, mutationLock);

        mutationLock.TripLocks.Should().Equal(days[0].TripId);
        mutationLock.DayLocks.Should().BeEmpty();
    }

    [Fact]
    public async Task Regenerate_ADay_NeverTakesAPlaceOfAnotherDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var (days, _) = await TripWithFreePlacesAsync(harness, TripTestData.Command());

        // The other day's places were never suggested to day 1, so they would rank first.
        var result = await RegenerateAsync(harness, days[0].ItineraryId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var visits = await CurrentVisitsAsync(harness, days[0]);
        visits.Should().NotBeEquivalentTo(days[0].VisitIds).And.NotIntersectWith(days[1].VisitIds);
    }

    [Fact]
    public async Task Regenerate_WhenOnlyOtherDaysPlacesRemain_KeepsTheDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(2);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());
        days.Should().OnlyContain(day => day.VisitIds.Length == 1);

        var result = await RegenerateAsync(harness, days[0].ItineraryId);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.NoAlternative);
        (await CurrentVisitsAsync(harness, days[0])).Should().Equal(days[0].VisitIds);
    }

    [Fact]
    public async Task Regenerate_MayReuseThePlaceOfACancelledDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(2);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());
        await SetStatusAsync(harness, days[1].ItineraryId, Itinerary.CancelledStatus);

        var result = await RegenerateAsync(harness, days[0].ItineraryId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await CurrentVisitsAsync(harness, days[0])).Should().Contain(days[1].VisitIds);
    }

    [Fact]
    public async Task Regenerate_DayOne_DoesNotSuggestTheTripEndPlace()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var endPlace = await TripTestData.SeedPoiAsync(harness.DbContext, "End place", latitude: 16.052m);
        var (days, _) = await TripWithFreePlacesAsync(
            harness, TripTestData.Command() with { EndPoiId = endPlace.Id });

        var result = await RegenerateAsync(harness, days[0].ItineraryId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await CurrentVisitsAsync(harness, days[0])).Should().NotContain(endPlace.Id);
    }

    [Fact]
    public async Task FillSuggestions_ForATripDay_SkipPlacesOfOtherDays()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        // One category each, so the variety limit of the fill never decides.
        await TripTestData.SeedPoiAsync(harness.DbContext, "Museum", latitude: 16.050m, category: "Culture");
        await TripTestData.SeedPoiAsync(harness.DbContext, "Park", latitude: 16.051m, category: "Nature");
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());
        var free = await TripTestData.SeedPoiAsync(
            harness.DbContext, "Market", latitude: 16.052m, category: "Shopping");
        var itinerary = await harness.DbContext.Itineraries
            .Include(item => item.Items)
            .ThenInclude(item => item.PointOfInterest)
            .ThenInclude(poi => poi!.Category)
            .SingleAsync(item => item.Id == days[0].ItineraryId);
        var request = await harness.DbContext.SchedulingRequests.SingleAsync(item => item.Id == days[0].RequestId);

        var suggestions = await new ItineraryVersionService(harness.DbContext, harness.Routing)
            .SuggestSpareTimeFillAsync(itinerary, request, Stops(days[0].VisitIds), CancellationToken.None);

        suggestions.Candidates.Select(candidate => candidate.Poi.Id).Should().Equal(free.Id);
    }

    [Fact]
    public async Task Evaluate_ATripDay_DoesNotRestAtAPlaceOfAnotherDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var restArea = await TripTestData.SeedPoiAsync(
            harness.DbContext, "Rest area", latitude: 16.051m, category: "Rest area");
        await TripTestData.SeedPoiAsync(harness.DbContext, "Museum", latitude: 16.050m);
        var days = await TripDays.CreateAsync(
            harness,
            TripTestData.Command() with { MandatoryPoiIds = [restArea.Id], RestPreference = RestPreference.Frequent });
        var other = days.Single(day => !day.VisitIds.Contains(restArea.Id));
        other.VisitIds.Should().NotBeEmpty();
        var request = await harness.DbContext.SchedulingRequests.SingleAsync(item => item.Id == other.RequestId);

        var evaluations = await new ItineraryVersionService(harness.DbContext, harness.Routing)
            .EvaluateStopVariantsAsync(
                request,
                [other.VisitIds.Select(id => new ItineraryStop(id, StayMinutes: 180)).ToArray()],
                CancellationToken.None);

        evaluations.Value[0].Plan!.Items.Select(item => item.PointOfInterestId).Should().NotContain(restArea.Id);
    }

    [Fact]
    public async Task Adjust_AddingAPlaceOfAnotherDay_IsRejectedAndNamesTheDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(2);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());
        var taken = days[1].VisitIds.Single();

        var result = await AdjustAsync(harness, days[0].ItineraryId, [.. days[0].VisitIds, taken]);

        result.ErrorCode.Should().Be(TripErrorCodes.PlaceUsedOnAnotherDay);
        result.ErrorMessage.Should().Be("This place is already on Day 2 of this trip.");
        result.ErrorMetadata["poiId"].Should().Be(taken);
        result.ErrorMetadata["dayNo"].Should().Be(2);
        (await TripDays.CurrentAsync(harness.DbContext, days[0].RequestId)).Version.Should().Be(1);
    }

    [Fact]
    public async Task Adjust_AddingTwoPlacesOfOtherDays_ReportsTheFirstInTheSentOrder()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(3);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command(3));
        days.Should().OnlyContain(day => day.VisitIds.Length == 1);

        var result = await AdjustAsync(
            harness, days[0].ItineraryId, [days[2].VisitIds[0], days[1].VisitIds[0]]);

        result.ErrorMetadata["poiId"].Should().Be(days[2].VisitIds[0]);
        result.ErrorMetadata["dayNo"].Should().Be(3);
    }

    [Fact]
    public async Task Adjust_ADayThatAlreadyHoldsADuplicate_CanStillBeReordered()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(2);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());
        var duplicate = days[1].VisitIds.Single();
        var itinerary = await harness.DbContext.Itineraries
            .Include(item => item.Items)
            .SingleAsync(item => item.Id == days[0].ItineraryId);
        var after = itinerary.Items.Max(item => item.PlannedDepartureUtc!.Value).AddMinutes(10);
        itinerary.AddItem(ItineraryItem.CreateVisit(
            itinerary.Items.Max(item => item.SequenceNo) + 1,
            duplicate,
            after,
            after.AddMinutes(60),
            isMandatory: false,
            estimatedCost: 0m,
            "Added before the trip rules"));
        await harness.DbContext.SaveChangesAsync();

        var result = await AdjustAsync(harness, days[0].ItineraryId, [duplicate, .. days[0].VisitIds]);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task Adjust_RemovingAChosenPlace_DropsItFromTheTrip()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var chosen = await harness.SeedAsync(2);
        var days = await TripDays.CreateAsync(
            harness, TripTestData.Command() with { MandatoryPoiIds = chosen });
        days.Should().OnlyContain(day => day.VisitIds.Length == 1);
        var free = await TripTestData.SeedPoiAsync(harness.DbContext, "Free place", latitude: 16.053m);

        var result = await AdjustAsync(harness, days[0].ItineraryId, [free.Id]);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await ChosenForTripAsync(harness)).Should().Equal(days[1].VisitIds);
        var trip = await new GetTripQueryHandler(harness.DbContext)
            .Handle(new GetTripQuery(days[0].TripId, TripTestData.Command().TravelerUserId), CancellationToken.None);
        trip.Value.UnplacedPlaces.Should().BeEmpty();
    }

    [Fact]
    public async Task Adjust_Failing_KeepsTheChosenPlacesOfTheTrip()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var chosen = await harness.SeedAsync(2);
        var days = await TripDays.CreateAsync(
            harness, TripTestData.Command() with { MandatoryPoiIds = chosen });

        var result = await AdjustAsync(harness, days[0].ItineraryId, [9999L]);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.StopInfeasible);
        (await ChosenForTripAsync(harness)).Should().BeEquivalentTo(chosen);
    }

    [Fact]
    public async Task Adjust_ReplayedKey_ReturnsTheSavedVersion_EvenAfterAnotherDayTookThePlace()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var (days, free) = await TripWithFreePlacesAsync(harness, TripTestData.Command());
        var key = Guid.NewGuid();
        long[] withFree = [.. days[0].VisitIds, free[0]];
        var first = await AdjustAsync(harness, days[0].ItineraryId, withFree, key);
        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        (await AdjustAsync(harness, days[0].ItineraryId, days[0].VisitIds)).IsSuccess.Should().BeTrue();
        (await AdjustAsync(harness, days[1].ItineraryId, [.. days[1].VisitIds, free[0]])).IsSuccess.Should().BeTrue();

        var replay = await AdjustAsync(harness, days[0].ItineraryId, withFree, key);

        replay.IsSuccess.Should().BeTrue(replay.ErrorMessage);
        replay.Value.ItineraryId.Should().Be(first.Value.ItineraryId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplaceSuggestions_ForATripDay_SkipPlacesOfOtherDays(bool indoorOnly)
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var (days, free) = await TripWithFreePlacesAsync(harness, TripTestData.Command());
        foreach (var poi in await harness.DbContext.PointsOfInterest.ToListAsync())
        {
            poi.ReviewIndoorOutdoor(IndoorOutdoorType.Indoor, TripTestData.Now);
        }

        await harness.DbContext.SaveChangesAsync();
        var item = (await TripDays.CurrentAsync(harness.DbContext, days[0].RequestId)).Items
            .Single(entry => entry.Kind == ItineraryItemKind.Visit);

        var suggested = await SuggestAsync(harness, new GetItinerarySuggestionsQuery(
            days[0].ItineraryId,
            TripTestData.Command().TravelerUserId,
            GetItinerarySuggestionsQuery.KindReplace,
            null,
            item.Id,
            indoorOnly));

        suggested.Should().BeEquivalentTo(free);
    }

    [Fact]
    public async Task FoodSuggestions_ForATripDay_SkipTheRestaurantOfAnotherDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var restaurant = await TripTestData.SeedPoiAsync(
            harness.DbContext, "Booked restaurant", latitude: 16.051m, category: PoiCategoryNames.FoodAndDrink);
        await TripTestData.SeedPoiAsync(harness.DbContext, "Museum", latitude: 16.050m);
        var days = await TripDays.CreateAsync(
            harness, TripTestData.Command() with { MandatoryPoiIds = [restaurant.Id] });
        var day = days.Single(entry => !entry.VisitIds.Contains(restaurant.Id));
        var free = await TripTestData.SeedPoiAsync(
            harness.DbContext, "Free restaurant", latitude: 16.052m, category: PoiCategoryNames.FoodAndDrink);
        var item = (await TripDays.CurrentAsync(harness.DbContext, day.RequestId)).Items
            .First(entry => entry.Kind == ItineraryItemKind.Visit);

        var suggested = await SuggestAsync(harness, new GetItinerarySuggestionsQuery(
            day.ItineraryId,
            TripTestData.Command().TravelerUserId,
            GetItinerarySuggestionsQuery.KindFood,
            item.Id,
            null));

        suggested.Should().Equal(free.Id);
    }

    private static async Task<long[]> SuggestAsync(
        CreateTripCommandHandlerTests.Harness harness,
        GetItinerarySuggestionsQuery query)
    {
        var result = await new GetItinerarySuggestionsQueryHandler(
            harness.DbContext,
            TripDays.Access(harness.DbContext),
            new ItineraryVersionService(harness.DbContext, harness.Routing),
            new NoTripadvisor()).Handle(query, CancellationToken.None);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        return result.Value.Items.Select(item => item.PoiId).ToArray();
    }

    private sealed class NoTripadvisor : ITripadvisorClient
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

    [Fact]
    public async Task Accept_OneDay_AcceptsEveryDraftDayOfTheTrip()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await ThreeDaysAsync(harness);

        var result = await AcceptAsync(harness, days[1].ItineraryId);

        result.Value.ItineraryId.Should().Be(days[1].ItineraryId);
        (await StatusesAsync(harness, days)).Should().AllBe(Itinerary.ActiveStatus);
    }

    [Fact]
    public async Task Accept_AnAlreadyActiveDay_StillAcceptsTheDraftDays()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await ThreeDaysAsync(harness);
        await SetStatusAsync(harness, days[1].ItineraryId, Itinerary.ActiveStatus);

        var result = await AcceptAsync(harness, days[1].ItineraryId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await StatusesAsync(harness, days)).Should().AllBe(Itinerary.ActiveStatus);
    }

    [Fact]
    public async Task Accept_SkipsCompletedAndCancelledSiblings_WithoutError()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await ThreeDaysAsync(harness);
        await SetStatusAsync(harness, days[0].ItineraryId, Itinerary.CompletedStatus);
        await SetStatusAsync(harness, days[2].ItineraryId, Itinerary.CancelledStatus);

        var result = await AcceptAsync(harness, days[1].ItineraryId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await StatusesAsync(harness, days)).Should().Equal(
            Itinerary.CompletedStatus, Itinerary.ActiveStatus, Itinerary.CancelledStatus);
    }

    [Fact]
    public async Task Accept_ACancelledDay_FailsAndChangesNoDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await ThreeDaysAsync(harness);
        await SetStatusAsync(harness, days[1].ItineraryId, Itinerary.CancelledStatus);

        var result = await AcceptAsync(harness, days[1].ItineraryId);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.InvalidState);
        (await StatusesAsync(harness, days)).Should().Equal(
            Itinerary.DraftStatus, Itinerary.CancelledStatus, Itinerary.DraftStatus);
    }

    [Fact]
    public async Task Accept_ADayAlreadyWalked_FailsAndChangesNoDay()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await ThreeDaysAsync(harness);
        await SetStatusAsync(harness, days[0].ItineraryId, Itinerary.ActiveStatus);
        await WalkAsync(harness, days[0]);

        var result = await AcceptAsync(harness, days[0].ItineraryId);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.InvalidState);
        (await StatusesAsync(harness, days)).Should().Equal(
            Itinerary.ActiveStatus, Itinerary.DraftStatus, Itinerary.DraftStatus);
    }

    [Fact]
    public async Task Accept_OnlyAcceptsTheCurrentVersionOfEachSibling()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var days = await ThreeDaysAsync(harness);
        var free = await TripTestData.SeedPoiAsync(harness.DbContext, "Free place", latitude: 16.055m);
        var adjusted = await AdjustAsync(harness, days[2].ItineraryId, [.. days[2].VisitIds, free.Id]);
        adjusted.IsSuccess.Should().BeTrue(adjusted.ErrorMessage);

        await AcceptAsync(harness, days[0].ItineraryId);

        var versions = await harness.DbContext.Itineraries
            .AsNoTracking()
            .Where(item => item.SchedulingRequestId == days[2].RequestId)
            .OrderBy(item => item.Version)
            .Select(item => item.Status)
            .ToArrayAsync();
        versions.Should().Equal(Itinerary.DraftStatus, Itinerary.ActiveStatus);
    }

    private static async Task<TripDays.TripDay[]> ThreeDaysAsync(CreateTripCommandHandlerTests.Harness harness)
    {
        await harness.SeedAsync(3);
        return await TripDays.CreateAsync(harness, TripTestData.Command(3));
    }

    private static Task<TripMate.Application.Common.Models.Result<ItineraryDetailResponse>> AcceptAsync(
        CreateTripCommandHandlerTests.Harness harness,
        long itineraryId) =>
        new AcceptItineraryCommandHandler(
            harness.DbContext,
            TripDays.Access(harness.DbContext),
            new TripDays.RecordingLock(),
            harness.Clock).Handle(
                new AcceptItineraryCommand(itineraryId, TripTestData.Command().TravelerUserId),
                CancellationToken.None);

    private static async Task<string[]> StatusesAsync(
        CreateTripCommandHandlerTests.Harness harness,
        TripDays.TripDay[] days)
    {
        var statuses = new List<string>(days.Length);
        foreach (var day in days)
        {
            statuses.Add((await TripDays.CurrentAsync(harness.DbContext, day.RequestId)).Status);
        }

        return [.. statuses];
    }

    /// <summary>Navigates the day to its end; the itinerary itself stays Active, as in production.</summary>
    private static async Task WalkAsync(
        CreateTripCommandHandlerTests.Harness harness,
        TripDays.TripDay day,
        bool skip = false)
    {
        var items = (await TripDays.CurrentAsync(harness.DbContext, day.RequestId)).Items
            .Where(item => item.Kind == ItineraryItemKind.Visit)
            .OrderBy(item => item.SequenceNo)
            .ToArray();
        var startedAt = items[0].PlannedArrivalUtc!.Value;
        var session = TripSession.Start(
            day.ItineraryId,
            day.ItineraryId,
            TripTestData.Command().TravelerUserId,
            Guid.NewGuid(),
            startedAt,
            startedAt.AddHours(12),
            items.Select(item => TripSessionItem.Snapshot(
                item.Id,
                item.SequenceNo,
                item.PointOfInterestId!.Value,
                "Stop",
                16.05m,
                108.21m,
                item.PlannedArrivalUtc!.Value,
                item.PlannedDepartureUtc!.Value,
                item.IsMandatory)).ToArray());
        foreach (var item in items)
        {
            if (skip)
            {
                session.SkipItem(item.Id, startedAt.AddMinutes(5));
            }
            else
            {
                session.ReachItem(item.Id, startedAt.AddMinutes(5));
            }
        }

        // A route with a skipped stop never finishes by itself; the traveler ends it.
        if (skip)
        {
            session.Finish(startedAt.AddMinutes(10));
        }

        session.CompletionReason.Should().Be(
            skip ? TripSession.TravelerStoppedReason : TripSession.RouteFinishedReason);
        harness.DbContext.TripSessions.Add(session);
        await harness.DbContext.SaveChangesAsync();
    }

    [Fact]
    public async Task Regenerate_AWalkedTripDay_IsRejected()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var (days, _) = await TripWithFreePlacesAsync(harness, TripTestData.Command());
        await SetStatusAsync(harness, days[0].ItineraryId, Itinerary.ActiveStatus);
        await WalkAsync(harness, days[0]);

        var result = await RegenerateAsync(harness, days[0].ItineraryId);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.InvalidState);
        (await CurrentVisitsAsync(harness, days[0])).Should().Equal(days[0].VisitIds);
    }

    [Theory]
    [InlineData(Itinerary.CompletedStatus)]
    [InlineData(Itinerary.CancelledStatus)]
    public async Task Regenerate_AFinishedOrCancelledTripDay_IsRejected(string status)
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var (days, _) = await TripWithFreePlacesAsync(harness, TripTestData.Command());
        await SetStatusAsync(harness, days[0].ItineraryId, status);

        var result = await RegenerateAsync(harness, days[0].ItineraryId);

        result.ErrorCode.Should().Be(ItineraryErrorCodes.InvalidState);
        (await CurrentVisitsAsync(harness, days[0])).Should().Equal(days[0].VisitIds);
    }

    [Fact]
    public async Task Regenerate_ReplayedKey_AfterTheDayWasWalked_ReturnsTheSavedVersion()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        var (days, _) = await TripWithFreePlacesAsync(harness, TripTestData.Command());
        var key = Guid.NewGuid();
        var first = await RegenerateAsync(harness, days[0].ItineraryId, key: key);
        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        await SetStatusAsync(harness, first.Value.ItineraryId, Itinerary.ActiveStatus);
        await WalkAsync(harness, days[0] with { ItineraryId = first.Value.ItineraryId });

        var replay = await RegenerateAsync(harness, days[0].ItineraryId, key: key);

        replay.IsSuccess.Should().BeTrue(replay.ErrorMessage);
        replay.Value.ItineraryId.Should().Be(first.Value.ItineraryId);
    }

    [Fact]
    public async Task Adjust_AddingAStopSkippedOnAnotherDay_IsRejected()
    {
        await using var harness = new CreateTripCommandHandlerTests.Harness();
        await harness.SeedAsync(2);
        var days = await TripDays.CreateAsync(harness, TripTestData.Command());
        await SetStatusAsync(harness, days[0].ItineraryId, Itinerary.ActiveStatus);
        await WalkAsync(harness, days[0], skip: true);
        var skipped = days[0].VisitIds.Single();

        var result = await AdjustAsync(harness, days[1].ItineraryId, [.. days[1].VisitIds, skipped]);

        result.ErrorCode.Should().Be(TripErrorCodes.PlaceUsedOnAnotherDay);
    }

    private static Task<TripMate.Application.Common.Models.Result<ItineraryDetailResponse>> AdjustAsync(
        CreateTripCommandHandlerTests.Harness harness,
        long itineraryId,
        long[] poiIds,
        Guid? key = null) =>
        new AdjustItineraryItemsCommandHandler(
            harness.DbContext,
            TripDays.Access(harness.DbContext),
            new ItineraryVersionService(harness.DbContext, harness.Routing),
            new TripDays.RecordingLock(),
            harness.Clock).Handle(
                new AdjustItineraryItemsCommand(
                    itineraryId, TripTestData.Command().TravelerUserId, key ?? Guid.NewGuid(), poiIds),
                CancellationToken.None);

    private static async Task<long[]> ChosenForTripAsync(CreateTripCommandHandlerTests.Harness harness)
    {
        var trip = await harness.DbContext.Trips.AsNoTracking().SingleAsync();
        return System.Text.Json.JsonSerializer.Deserialize<long[]>(trip.MandatoryPoiIdsJson)!;
    }

    private static ItineraryStop[] Stops(IEnumerable<long> poiIds) =>
        poiIds.Select(id => new ItineraryStop(id)).ToArray();

    /// <summary>Two places are planned, one per day; two more appear afterwards, so no day holds them.</summary>
    private static async Task<(TripDays.TripDay[] Days, long[] FreeIds)> TripWithFreePlacesAsync(
        CreateTripCommandHandlerTests.Harness harness,
        CreateTripCommand command)
    {
        await harness.SeedAsync(2);
        var days = await TripDays.CreateAsync(harness, command);
        days.Should().OnlyContain(day => day.VisitIds.Length == 1);
        var first = await TripTestData.SeedPoiAsync(harness.DbContext, "Free place A", latitude: 16.053m);
        var second = await TripTestData.SeedPoiAsync(harness.DbContext, "Free place B", latitude: 16.054m);
        return (days, [first.Id, second.Id]);
    }

    private static async Task<long[]> CurrentVisitsAsync(
        CreateTripCommandHandlerTests.Harness harness,
        TripDays.TripDay day) =>
        TripDays.VisitIds(await TripDays.CurrentAsync(harness.DbContext, day.RequestId));

    private static async Task SetStatusAsync(
        CreateTripCommandHandlerTests.Harness harness,
        long itineraryId,
        string status)
    {
        var itinerary = await harness.DbContext.Itineraries.SingleAsync(item => item.Id == itineraryId);
        harness.DbContext.Entry(itinerary).Property(item => item.Status).CurrentValue = status;
        await harness.DbContext.SaveChangesAsync();
    }

    private static Task<TripMate.Application.Common.Models.Result<ItineraryDetailResponse>> RegenerateAsync(
        CreateTripCommandHandlerTests.Harness harness,
        long itineraryId,
        IItineraryMutationLock? mutationLock = null,
        Guid? key = null) =>
        new RegenerateItineraryCommandHandler(
            harness.DbContext,
            TripDays.Access(harness.DbContext),
            new ItineraryVersionService(harness.DbContext, harness.Routing),
            mutationLock ?? new TripDays.RecordingLock(),
            harness.Clock).Handle(
                new RegenerateItineraryCommand(
                    itineraryId, TripTestData.Command().TravelerUserId, key ?? Guid.NewGuid()),
                CancellationToken.None);
}