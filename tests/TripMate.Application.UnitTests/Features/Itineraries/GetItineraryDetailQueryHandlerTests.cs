using FluentAssertions;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.GetDetail;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class GetItineraryDetailQueryHandlerTests
{
    private static readonly DateTimeOffset StartAtUtc = new(2026, 10, 20, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ToResponse_UsesPersistedRoadDurationInsteadOfTheArrivalGap()
    {
        var itinerary = Itinerary.CreateManual(1, "Travel duration", Itinerary.ActiveStatus, StartAtUtc);
        itinerary.AddItem(ItineraryItem.CreateVisit(
            1,
            101,
            StartAtUtc,
            StartAtUtc.AddMinutes(30),
            false,
            0m,
            null,
            travelDurationToNextMinutes: 15));
        itinerary.AddItem(ItineraryItem.CreateVisit(
            2,
            102,
            StartAtUtc.AddMinutes(65),
            StartAtUtc.AddMinutes(95),
            false,
            0m,
            null));

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1);

        response.Items.ElementAt(0).TravelDurationFromPreviousMinutes.Should().BeNull();
        response.Items.ElementAt(1).TravelDurationFromPreviousMinutes.Should().Be(15);
    }

    /// <summary>ADR-002 (G2): the detail says how the schedule was produced, and nothing for older itineraries.</summary>
    [Fact]
    public void ToResponse_ReturnsTheSavedScheduleProvenance_AndNullWhenNoneWasSaved()
    {
        var recorded = Itinerary.CreateManual(1, "Recorded", Itinerary.ActiveStatus, StartAtUtc);
        recorded.RecordGenerationProvenance("heuristic_fallback_csp_time_limit", "Lexicographic", false, true);
        var legacy = Itinerary.CreateManual(1, "Legacy", Itinerary.ActiveStatus, StartAtUtc);

        var recordedResponse = GetItineraryDetailQueryHandler.ToResponse(recorded, true, 1);
        var legacyResponse = GetItineraryDetailQueryHandler.ToResponse(legacy, true, 1);

        recordedResponse.Provenance.Should().Be(new SchedulingProvenanceDto(
            "heuristic_fallback_csp_time_limit",
            SchedulingSolverKinds.CspFallback,
            "Lexicographic",
            SearchCompleted: false,
            TimeOfDayRefined: true));
        legacyResponse.Provenance.Should().BeNull();
    }

    [Fact]
    public void ToResponse_WhenPreviousItemHasNoPersistedRoadDuration_ReturnsNull()
    {
        var itinerary = Itinerary.CreateManual(1, "Legacy itinerary", Itinerary.ActiveStatus, StartAtUtc);
        itinerary.AddItem(ItineraryItem.CreateVisit(
            1,
            101,
            StartAtUtc,
            StartAtUtc.AddMinutes(30),
            false,
            0m,
            null));
        itinerary.AddItem(ItineraryItem.CreateVisit(
            2,
            102,
            StartAtUtc.AddMinutes(65),
            StartAtUtc.AddMinutes(95),
            false,
            0m,
            null));

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1);

        response.Items.ElementAt(1).TravelDurationFromPreviousMinutes.Should().BeNull();
    }

    [Fact]
    public void ToResponse_ReturnsLegDistanceAndModeFromThePreviousStop()
    {
        var itinerary = Itinerary.CreateManual(1, "Legs", Itinerary.ActiveStatus, StartAtUtc);
        itinerary.AddItem(ItineraryItem.CreateVisit(
            1, 101, StartAtUtc, StartAtUtc.AddMinutes(30), false, 0m, null,
            travelDurationToNextMinutes: 22,
            travelDistanceToNextMeters: 9_400,
            transportModeToNext: TransportMode.Walking));
        itinerary.AddItem(ItineraryItem.CreateVisit(
            2, 102, StartAtUtc.AddMinutes(60), StartAtUtc.AddMinutes(90), false, 0m, null));

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1);

        response.Items.ElementAt(0).TravelDistanceFromPreviousMeters.Should().BeNull();
        response.Items.ElementAt(0).TransportModeFromPrevious.Should().BeNull();
        response.Items.ElementAt(1).TravelDistanceFromPreviousMeters.Should().Be(9_400);
        response.Items.ElementAt(1).TransportModeFromPrevious.Should().Be(TransportMode.Walking);
    }

    [Fact]
    public void ToResponse_WithRequestThatReturnsToStart_UsesTheStartAsTheEnd()
    {
        var request = CreateRequest(TransportMode.Motorbike, endPoiId: null);
        var itinerary = Itinerary.CreateManual(1, "Round trip", Itinerary.ActiveStatus, StartAtUtc);

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, request, endPoi: null);

        response.SchedulingRequestId.Should().Be(request.Id);
        response.TransportMode.Should().Be(TransportMode.Motorbike);
        response.BudgetVnd.Should().Be(800_000m);
        response.StartLocation.Should().Be(new ItineraryLocationDto(16.0544m, 108.2022m, null));
        response.EndLocation.Should().Be(response.StartLocation);
    }

    [Fact]
    public void ToResponse_KeepsTheStoredGeneratedTitle_ForTheClientsToRecognise()
    {
        var itinerary = Itinerary.CreateManual(1, "Generated itinerary - 24 Nov 2026", Itinerary.ActiveStatus, StartAtUtc);

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1);

        response.Title.Should().Be("Generated itinerary - 24 Nov 2026");
    }

    [Fact]
    public async Task ToResponse_WithEndPoi_UsesItsLocationAndAddress()
    {
        await using var dbContext = TestDbContext.Create();
        var endPoi = PointOfInterest.Create(
            PoiCategory.Create("Beach", null), "My Khe Beach", 16.069967m, 108.246066m, 1, StartAtUtc,
            "Công viên Biển Đông, Phước Mỹ, Đà Nẵng");
        dbContext.PointsOfInterest.Add(endPoi);
        await dbContext.SaveChangesAsync();
        var request = CreateRequest(TransportMode.Car, endPoiId: endPoi.Id);
        var itinerary = Itinerary.CreateManual(1, "One way", Itinerary.ActiveStatus, StartAtUtc);

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, request, endPoi);

        response.EndLocation.Should().Be(
            new ItineraryLocationDto(16.069967m, 108.246066m, "Công viên Biển Đông, Phước Mỹ, Đà Nẵng", "My Khe Beach"));
    }

    [Fact]
    public async Task ToResponse_ReturnsBoundaryLegsAndLocationNames_KeepingItem0PreviousNull()
    {
        await using var dbContext = TestDbContext.Create();
        var stop1 = PointOfInterest.Create(
            PoiCategory.Create("Culture", null), "Công Viên Mỹ Khê", 16.06m, 108.24m, 1, StartAtUtc, "Võ Nguyên Giáp");
        var endPoi = PointOfInterest.Create(
            PoiCategory.Create("Beach", null), "Bãi biển Mỹ Khê", 16.07m, 108.25m, 1, StartAtUtc, "Phước Mỹ, Đà Nẵng");
        dbContext.PointsOfInterest.AddRange(stop1, endPoi);
        await dbContext.SaveChangesAsync();

        var roundTripRequest = CreateRequest(TransportMode.Motorbike, endPoiId: null, startLocationName: "Chợ Cồn");
        var roundTripItinerary = Itinerary.CreateCspGenerated(roundTripRequest, "Round Trip", StartAtUtc, StartAtUtc.AddHours(3));
        roundTripItinerary.RecordBoundaryLegs(12, 4_200, 15, 5_100);
        roundTripItinerary.AddItem(ItineraryItem.CreateVisit(
            1, stop1.Id, StartAtUtc.AddMinutes(22), StartAtUtc.AddMinutes(82), false, 0m, "Suggested"));
        dbContext.Itineraries.Add(roundTripItinerary);
        await dbContext.SaveChangesAsync();

        var roundTrip = GetItineraryDetailQueryHandler.ToResponse(roundTripItinerary, true, roundTripRequest, endPoi: null);

        roundTrip.StartLocation.Should().Be(new ItineraryLocationDto(16.0544m, 108.2022m, null, "Chợ Cồn"));
        roundTrip.EndLocation.Should().Be(new ItineraryLocationDto(16.0544m, 108.2022m, null, "Chợ Cồn"));
        roundTrip.InitialLeg.Should().Be(new ItineraryBoundaryLegDto(12, 4_200, TransportMode.Motorbike));
        roundTrip.ReturnLeg.Should().Be(new ItineraryBoundaryLegDto(15, 5_100, TransportMode.Motorbike));
        roundTrip.Items.ElementAt(0).TravelDurationFromPreviousMinutes.Should().BeNull();
        roundTrip.Items.ElementAt(0).TravelDistanceFromPreviousMeters.Should().BeNull();
        roundTrip.Items.ElementAt(0).TransportModeFromPrevious.Should().BeNull();

        var oneWayRequest = CreateRequest(TransportMode.Car, endPoiId: endPoi.Id, startLocationName: "Chợ Cồn");
        var oneWayItinerary = Itinerary.CreateCspGenerated(oneWayRequest, "One Way", StartAtUtc, StartAtUtc.AddHours(3));
        oneWayItinerary.RecordBoundaryLegs(10, 3_500, 8, null);

        var oneWay = GetItineraryDetailQueryHandler.ToResponse(oneWayItinerary, true, oneWayRequest, endPoi);
        oneWay.StartLocation.Should().Be(new ItineraryLocationDto(16.0544m, 108.2022m, null, "Chợ Cồn"));
        oneWay.EndLocation.Should().Be(new ItineraryLocationDto(16.07m, 108.25m, "Phước Mỹ, Đà Nẵng", "Bãi biển Mỹ Khê"));
        oneWay.InitialLeg.Should().Be(new ItineraryBoundaryLegDto(10, 3_500, TransportMode.Car));
        oneWay.ReturnLeg.Should().Be(new ItineraryBoundaryLegDto(8, null, TransportMode.Car));
    }

    [Fact]
    public void ToResponse_WhenBoundaryLegsAreNull_ReturnsNullInitialAndReturnLegs()
    {
        var request = CreateRequest(TransportMode.Motorbike, endPoiId: null);
        var legacy = Itinerary.CreateManual(1, "Legacy", Itinerary.ActiveStatus, StartAtUtc);

        var withRequest = GetItineraryDetailQueryHandler.ToResponse(legacy, true, request, endPoi: null);
        var withoutRequest = GetItineraryDetailQueryHandler.ToResponse(legacy, true, 0);

        withRequest.InitialLeg.Should().BeNull();
        withRequest.ReturnLeg.Should().BeNull();
        withRequest.StartLocation!.Name.Should().BeNull();
        withoutRequest.InitialLeg.Should().BeNull();
        withoutRequest.ReturnLeg.Should().BeNull();
    }

    [Fact]
    public async Task ToResponse_ReturnsTheStopAddress()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = PointOfInterest.Create(
            PoiCategory.Create("Museum", null), "Cham Museum", 16.06m, 108.22m, 1, StartAtUtc, "02 2 Tháng 9, Hải Châu");
        dbContext.PointsOfInterest.Add(museum);
        await dbContext.SaveChangesAsync();
        var itinerary = Itinerary.CreateManual(1, "Address", Itinerary.ActiveStatus, StartAtUtc);
        itinerary.AddItem(ItineraryItem.CreateVisit(
            1, museum.Id, StartAtUtc, StartAtUtc.AddMinutes(60), false, 60000m, null));
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1);

        response.Items.Single().Address.Should().Be("02 2 Tháng 9, Hải Châu");
    }

    // UC-10 phase 2 (AC-A2.4): "shortened" compares the stay with the catalog duration (60 here), never with the
    // paced one, and a stay the traveler typed is never reported as shortened.
    [Theory]
    [InlineData(70, false, false)]
    [InlineData(65, false, false)]
    [InlineData(60, false, false)]
    [InlineData(55, false, true)]
    [InlineData(45, true, false)]
    public async Task ToResponse_IsDurationCompressed_UsesTheCatalogDuration(int stayMinutes, bool custom, bool expectedCompressed)
    {
        await using var dbContext = TestDbContext.Create();
        var museum = PointOfInterest.Create(
            PoiCategory.Create("Museum", null), "Cham Museum", 16.06m, 108.22m, 1, StartAtUtc, averageVisitDurationMinutes: 60);
        dbContext.PointsOfInterest.Add(museum);
        await dbContext.SaveChangesAsync();
        var itinerary = Itinerary.CreateManual(1, "Paced", Itinerary.ActiveStatus, StartAtUtc);
        var item = ItineraryItem.CreateVisit(
            1, museum.Id, StartAtUtc, StartAtUtc.AddMinutes(stayMinutes), false, 60000m, null);
        item.MarkOrigin(isStayCustom: custom, addedByFill: false);
        itinerary.AddItem(item);
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1);

        response.Items.Single().IsDurationCompressed.Should().Be(expectedCompressed);
    }

    private static SchedulingRequest CreateRequest(
        TransportMode transportMode,
        long? endPoiId,
        string? startLocationName = null) =>
        SchedulingRequest.Create(
            42,
            Guid.NewGuid(),
            new string('a', SchedulingRequest.RequestHashLength),
            StartAtUtc,
            "Asia/Ho_Chi_Minh",
            16.0544m,
            108.2022m,
            16.0471m,
            108.2068m,
            endPoiId,
            endPoiId is null,
            480,
            transportMode,
            10m,
            800_000m,
            "[]",
            RestPreference.None,
            StartAtUtc.AddHours(-1),
            startLocationName);

    [Fact]
    public async Task ToResponse_DerivesCostKindFromTheStopCategory()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = PointOfInterest.Create(
            PoiCategory.Create("Museum", null), "Cham Museum", 16.06m, 108.22m, 1, StartAtUtc);
        var restaurant = PointOfInterest.Create(
            PoiCategory.Create(PoiCategoryNames.FoodAndDrink, null), "Mi Quang Ba Mua", 16.07m, 108.22m, 1, StartAtUtc);
        dbContext.PointsOfInterest.AddRange(museum, restaurant);
        await dbContext.SaveChangesAsync();

        var itinerary = Itinerary.CreateManual(1, "Cost kinds", Itinerary.ActiveStatus, StartAtUtc);
        itinerary.AddItem(ItineraryItem.CreateVisit(
            1, museum.Id, StartAtUtc, StartAtUtc.AddMinutes(60), false, 60000m, null, travelDurationToNextMinutes: 5));
        itinerary.AddItem(ItineraryItem.CreateVisit(
            2, restaurant.Id, StartAtUtc.AddMinutes(65), StartAtUtc.AddMinutes(110), false, 50000m, null));
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1);

        response.Items.Select(item => item.CostKind).Should()
            .Equal(CostKind.AdmissionTicket, CostKind.AverageSpend);
    }

    [Fact]
    public async Task ToResponse_DetectsCompressedDurationWhenStayIsShorterThanPoiAverage()
    {
        await using var dbContext = TestDbContext.Create();
        var museum = PointOfInterest.Create(
            PoiCategory.Create("Museum", null), "Cham Museum", 16.06m, 108.22m, 1, StartAtUtc, averageVisitDurationMinutes: 60);
        dbContext.PointsOfInterest.Add(museum);
        await dbContext.SaveChangesAsync();

        var itinerary = Itinerary.CreateManual(1, "Compressed visit", Itinerary.ActiveStatus, StartAtUtc);
        // Compressed to 45m (< 60m average)
        itinerary.AddItem(ItineraryItem.CreateVisit(
            1, museum.Id, StartAtUtc, StartAtUtc.AddMinutes(45), false, 60000m, null));
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1);

        response.Items.Single().IsDurationCompressed.Should().BeTrue();
    }

    [Fact]
    public async Task LoadThumbnailsAsync_ReturnsFirstPhotoBySortOrderAndNullWhenMissing()
    {
        await using var dbContext = TestDbContext.Create();
        var cat = PoiCategory.Create("Nature", null);
        var withPhotos = PointOfInterest.Create(cat, "APEC Park", 16.058m, 108.223m, 1, StartAtUtc);
        var withoutPhotos = PointOfInterest.Create(cat, "Dragon Bridge", 16.061m, 108.230m, 1, StartAtUtc);
        dbContext.PointsOfInterest.AddRange(withPhotos, withoutPhotos);
        dbContext.PoiPhotos.AddRange(
            PoiPhoto.Create(withPhotos, "https://cdn.example/second.jpg", sortOrder: 2),
            PoiPhoto.Create(withPhotos, "https://cdn.example/first.jpg", sortOrder: 0));
        await dbContext.SaveChangesAsync();

        var itinerary = Itinerary.CreateManual(1, "Thumbnails", Itinerary.DraftStatus, StartAtUtc);
        itinerary.AddItem(ItineraryItem.CreateVisit(1, withPhotos.Id, StartAtUtc, StartAtUtc.AddMinutes(45), false, 0m, null));
        itinerary.AddItem(ItineraryItem.CreateVisit(2, withoutPhotos.Id, StartAtUtc.AddMinutes(55), StartAtUtc.AddMinutes(85), false, 0m, null));
        dbContext.Itineraries.Add(itinerary);
        await dbContext.SaveChangesAsync();

        var thumbnails = await GetItineraryDetailQueryHandler.LoadThumbnailsAsync(dbContext, itinerary, CancellationToken.None);
        var response = GetItineraryDetailQueryHandler.ToResponse(itinerary, true, 1, thumbnails: thumbnails);

        var items = response.Items.ToList();
        items[0].ThumbnailUrl.Should().Be("https://cdn.example/first.jpg");
        items[1].ThumbnailUrl.Should().BeNull();
    }
}