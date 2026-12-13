using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.Regenerate;
using TripMate.Application.Features.Trips.Create;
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
        IItineraryMutationLock? mutationLock = null) =>
        new RegenerateItineraryCommandHandler(
            harness.DbContext,
            TripDays.Access(harness.DbContext),
            new ItineraryVersionService(harness.DbContext, harness.Routing),
            mutationLock ?? new TripDays.RecordingLock(),
            harness.Clock).Handle(
                new RegenerateItineraryCommand(itineraryId, TripTestData.Command().TravelerUserId, Guid.NewGuid()),
                CancellationToken.None);
}