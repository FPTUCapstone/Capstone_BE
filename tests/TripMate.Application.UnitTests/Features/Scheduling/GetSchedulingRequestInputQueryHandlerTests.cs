using FluentAssertions;

using TripMate.Application.Features.Scheduling.GetInput;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// QA 2026-12-19 F07: "plan again" reads back what the traveler entered for that trip, not the last form typed on
/// the device.
/// </summary>
public sealed class GetSchedulingRequestInputQueryHandlerTests
{
    // 08:00 in Vietnam.
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_TheOwner_ReadsBackEveryInputOfThatRequest()
    {
        await using var dbContext = TestDbContext.Create();
        var (bridge, museum, hotel) = await AddPlacesAsync(dbContext);
        var request = Request(
            42, Start, availableMinutes: 540, mandatory: $"[{museum.Id},{bridge.Id}]",
            exploration: bridge, endPoiId: hotel.Id, returnToStart: false, startName: "Nang Capsule Hostel");
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();

        var result = await HandleAsync(dbContext, request.Id, 42);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var input = result.Value;
        input.SchedulingRequestId.Should().Be(request.Id);
        input.StartAtUtc.Should().Be(Start);
        input.TimeZoneId.Should().Be("Asia/Ho_Chi_Minh");
        input.AvailableMinutes.Should().Be(540);
        input.Start.Name.Should().Be("Nang Capsule Hostel");
        input.Start.Latitude.Should().Be(16.0700m);
        input.Exploration.Name.Should().Be("Dragon Bridge");
        input.Exploration.PoiId.Should().Be(bridge.Id);
        input.EndPoi!.PoiId.Should().Be(hotel.Id);
        input.EndPoi.Name.Should().Be("Sea Breeze Condotel");
        input.ReturnToStart.Should().BeFalse();
        input.TransportMode.Should().Be(TransportMode.Car);
        input.SearchRadiusKm.Should().Be(10m);
        input.BudgetVnd.Should().Be(800_000m);
        input.RestPreference.Should().Be(RestPreference.Auto);
        input.LunchBreak.Should().BeTrue();
        // In the stored order, with what the form shows for each place.
        input.MandatoryPois.Select(poi => poi.Id).Should().Equal(museum.Id, bridge.Id);
        input.MandatoryPois[0].AverageVisitDurationMinutes.Should().Be(120);
        input.MandatoryPois[0].EstimatedVisitCost.Should().Be(60_000m);
        input.UnavailablePlaceCount.Should().Be(0);
        input.Trip.Should().BeNull();
    }

    [Fact]
    public async Task Handle_APlaceThatIsNoLongerActive_IsLeftOutAndCounted()
    {
        await using var dbContext = TestDbContext.Create();
        var (bridge, museum, _) = await AddPlacesAsync(dbContext);
        var request = Request(42, Start, 540, $"[{museum.Id},{bridge.Id}]", bridge);
        dbContext.SchedulingRequests.Add(request);
        museum.TryDeactivate(Start);
        await dbContext.SaveChangesAsync();

        var result = await HandleAsync(dbContext, request.Id, 42);

        result.Value.MandatoryPois.Select(poi => poi.Id).Should().Equal(bridge.Id);
        result.Value.UnavailablePlaceCount.Should().Be(1);
    }

    [Fact]
    public async Task Handle_AnotherTraveler_GetsNotFound()
    {
        await using var dbContext = TestDbContext.Create();
        var (bridge, _, _) = await AddPlacesAsync(dbContext);
        var request = Request(42, Start, 540, "[]", bridge);
        dbContext.SchedulingRequests.Add(request);
        await dbContext.SaveChangesAsync();

        var result = await HandleAsync(dbContext, request.Id, 43);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(GetSchedulingRequestInputQuery.NotFoundCode);
    }

    [Fact]
    public async Task Handle_ADayOfATrip_ReadsTheWholeTrip()
    {
        await using var dbContext = TestDbContext.Create();
        var (bridge, museum, hotel) = await AddPlacesAsync(dbContext);
        var owner = Guid.NewGuid();
        var trip = Trip.Reserve(
            42, Guid.NewGuid(), new string('b', SchedulingRequest.RequestHashLength), "QA 2 ngày",
            new DateOnly(2026, 12, 22), 2, "Asia/Ho_Chi_Minh", hotel.Id, 2_000_000m,
            [bridge.Id, museum.Id], owner, Start.AddHours(1), Start.AddHours(-1));
        dbContext.Trips.Add(trip);
        await dbContext.SaveChangesAsync();
        var first = Request(42, Start, 540, $"[{bridge.Id}]", bridge, endPoiId: hotel.Id, returnToStart: false,
            startName: "Cầu Rồng");
        first.AssignToTripDay(trip, 1);
        // Day 2 starts 07:30 at the lodging and goes back to the start of the trip.
        var second = Request(42, Start.AddDays(1).AddMinutes(-30), 600, $"[{museum.Id}]", bridge,
            startName: "Sea Breeze Condotel");
        second.AssignToTripDay(trip, 2);
        dbContext.SchedulingRequests.AddRange(first, second);
        await dbContext.SaveChangesAsync();

        var result = await HandleAsync(dbContext, second.Id, 42);

        var input = result.Value;
        input.StartAtUtc.Should().Be(Start);
        input.Start.Name.Should().Be("Cầu Rồng");
        input.BudgetVnd.Should().Be(2_000_000m);
        input.MandatoryPois.Select(poi => poi.Id).Should().Equal(bridge.Id, museum.Id);
        // The end place of the trip is the last day's one, not the lodging day 1 goes back to.
        input.EndPoi.Should().BeNull();
        input.ReturnToStart.Should().BeTrue();
        input.Trip!.Title.Should().Be("QA 2 ngày");
        input.Trip.Lodging!.PoiId.Should().Be(hotel.Id);
        input.Trip.Days.Should().Equal(
            new SchedulingTripDay(new TimeOnly(8, 0), new TimeOnly(17, 0)),
            new SchedulingTripDay(new TimeOnly(7, 30), new TimeOnly(17, 30)));
    }

    private static Task<TripMate.Application.Common.Models.Result<SchedulingRequestInput>> HandleAsync(
        TestDbContext dbContext,
        long requestId,
        long travelerUserId) =>
        new GetSchedulingRequestInputQueryHandler(dbContext)
            .Handle(new GetSchedulingRequestInputQuery(requestId, travelerUserId), CancellationToken.None);

    private static async Task<(PointOfInterest Bridge, PointOfInterest Museum, PointOfInterest Hotel)> AddPlacesAsync(
        TestDbContext dbContext)
    {
        var category = PoiCategory.Create("Culture", null);
        var bridge = Place(category, "Dragon Bridge", 16.0612m, 45);
        var museum = Place(category, "Cham Museum", 16.0604m, 120);
        var hotel = Place(category, "Sea Breeze Condotel", 16.0650m, 60);
        dbContext.PointsOfInterest.AddRange(bridge, museum, hotel);
        await dbContext.SaveChangesAsync();
        return (bridge, museum, hotel);
    }

    private static PointOfInterest Place(PoiCategory category, string name, decimal latitude, int visitMinutes)
    {
        var poi = PointOfInterest.Create(
            category, name, latitude, 108.2270m, 1, Start, averageVisitDurationMinutes: visitMinutes);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/place", Start);
        for (byte day = 0; day < 7; day++)
        {
            poi.AddOpeningHour(PoiOpeningHour.Create(day, new TimeOnly(7, 0), new TimeOnly(20, 0), false));
        }

        return poi;
    }

    private static SchedulingRequest Request(
        long travelerUserId,
        DateTimeOffset startAt,
        int availableMinutes,
        string mandatory,
        PointOfInterest exploration,
        long? endPoiId = null,
        bool returnToStart = true,
        string? startName = null) =>
        SchedulingRequest.Create(
            travelerUserId, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength), startAt,
            "Asia/Ho_Chi_Minh", 16.0700m, 108.2240m, exploration.Latitude, exploration.Longitude, endPoiId,
            returnToStart, availableMinutes, TransportMode.Car, 10m, 800_000m, mandatory, RestPreference.Auto,
            startAt.AddDays(-1), startName, lunchBreak: true);
}