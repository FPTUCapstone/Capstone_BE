using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.PointsOfInterest.Search;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Search;

public class SearchSelectablePoisQueryHandlerTests
{
    [Fact]
    public async Task Handle_ReturnsOnlyActivePoisWithKnownOpeningHoursInsideRadius()
    {
        await using var dbContext = TestDbContext.Create();
        var category = PoiCategory.Create("Museum", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();

        var eligible = CreatePoi(category, "Cham Museum", 16.043m, 108.222m);
        eligible.ConfigurePlanningMetadata(60_000m, "https://example.com/cham", SeedTime);
        eligible.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(7, 30), new TimeOnly(17, 0), false));
        var missingHours = CreatePoi(category, "Unverified POI", 16.044m, 108.223m);
        var farAway = CreatePoi(category, "Far Away", 16.300m, 108.300m);
        farAway.ConfigurePlanningMetadata(0m, "https://example.com/far-away", SeedTime);
        farAway.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(7, 30), new TimeOnly(17, 0), false));
        var missingVerification = CreatePoi(category, "Missing verification", 16.042m, 108.221m);
        missingVerification.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(7, 30), new TimeOnly(17, 0), false));
        dbContext.PointsOfInterest.AddRange(eligible, missingHours, farAway, missingVerification);
        await dbContext.SaveChangesAsync();

        var handler = CreateHandler(dbContext);
        var result = await handler.Handle(
            new SearchSelectablePoisQuery(null, 16.043m, 108.222m, 5, 1, 20),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().ContainSingle();
        result.Value.Items.Single().Name.Should().Be("Cham Museum");
        result.Value.Items.Single().OpeningHoursKnown.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_WithoutLocation_SearchesEligiblePoisByName()
    {
        await using var dbContext = TestDbContext.Create();
        var category = PoiCategory.Create("Museum", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();

        var matchingPoi = CreatePoi(category, "Cham Museum", 16.043m, 108.222m);
        matchingPoi.ConfigurePlanningMetadata(60_000m, "https://example.com/cham", SeedTime);
        matchingPoi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(7, 30), new TimeOnly(17, 0), false));
        var otherPoi = CreatePoi(category, "Museum of Da Nang", 16.044m, 108.223m);
        otherPoi.ConfigurePlanningMetadata(0m, "https://example.com/other", SeedTime);
        otherPoi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(7, 30), new TimeOnly(17, 0), false));
        dbContext.PointsOfInterest.AddRange(matchingPoi, otherPoi);
        await dbContext.SaveChangesAsync();

        var handler = CreateHandler(dbContext);
        var result = await handler.Handle(
            new SearchSelectablePoisQuery("Cham", null, null, null, 1, 20),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().ContainSingle();
        result.Value.Items.Single().Name.Should().Be("Cham Museum");
    }

    [Fact]
    public async Task Handle_WhenRequestedPageOffsetExceedsIntRange_ReturnsAnEmptyPage()
    {
        await using var dbContext = TestDbContext.Create();
        var category = PoiCategory.Create("Museum", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();

        var poi = CreatePoi(category, "Cham Museum", 16.043m, 108.222m);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/cham", SeedTime);
        poi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(7, 30), new TimeOnly(17, 0), false));
        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();

        var handler = CreateHandler(dbContext);
        var result = await handler.Handle(
            new SearchSelectablePoisQuery(null, null, null, null, int.MaxValue, 50),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(1);
        result.Value.Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData(PoiCategoryNames.FoodAndDrink, true, 1)]
    [InlineData(PoiCategoryNames.FoodAndDrink, false, 2)]
    [InlineData("Cafe", true, 1)]
    [InlineData("Cafe", false, 2)]
    public async Task Handle_ExcludeFoodAndDrink_HidesRestaurantsOnlyWhenAsked(string categoryName, bool excludeFoodAndDrink, int expectedCount)
    {
        await using var dbContext = TestDbContext.Create();
        var museums = PoiCategory.Create("Museum", null);
        var food = PoiCategory.Create(categoryName, null);
        dbContext.PoiCategories.AddRange(museums, food);
        await dbContext.SaveChangesAsync();

        var museum = CreatePoi(museums, "Cham Museum", 16.043m, 108.222m);
        var restaurant = CreatePoi(food, "Mi Quang Ba Mua", 16.044m, 108.223m);
        foreach (var poi in new[] { museum, restaurant })
        {
            poi.ConfigurePlanningMetadata(50_000m, "https://example.com/" + poi.Name.Length, SeedTime);
            poi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(7, 0), new TimeOnly(21, 0), false));
        }

        dbContext.PointsOfInterest.AddRange(museum, restaurant);
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext).Handle(
            new SearchSelectablePoisQuery(null, null, null, null, 1, 20, ExcludeFoodAndDrink: excludeFoodAndDrink),
            CancellationToken.None);

        result.Value.Items.Should().HaveCount(expectedCount);
        if (excludeFoodAndDrink)
        {
            result.Value.Items.Single().Name.Should().Be("Cham Museum");
        }
    }

    [Fact]
    public async Task Handle_FavoritesOnly_ReturnsOnlyTheCurrentTravelersFavorites()
    {
        await using var dbContext = CreateFavoritesDb();
        var category = PoiCategory.Create("Museum", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();

        var mine = CreatePlanningReadyPoi(category, "Cham Museum", 16.043m, 108.222m);
        var theirs = CreatePlanningReadyPoi(category, "Dragon Bridge", 16.061m, 108.227m);
        var notFavorite = CreatePlanningReadyPoi(category, "Han Market", 16.068m, 108.224m);
        dbContext.PointsOfInterest.AddRange(mine, theirs, notFavorite);
        await dbContext.SaveChangesAsync();
        dbContext.PoiFavorites.AddRange(
            PoiFavorite.Create(CurrentTravelerId, mine.Id, SeedTime),
            PoiFavorite.Create(OtherTravelerId, theirs.Id, SeedTime));
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext, CurrentTravelerId).Handle(
            new SearchSelectablePoisQuery(null, null, null, null, 1, 20, FavoritesOnly: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.Name).Should().Equal("Cham Museum");
        result.Value.TotalCount.Should().Be(1);
    }

    [Fact]
    public async Task Handle_FavoritesOnly_KeepsPlannerFiltersAndCountsHiddenFavorites()
    {
        await using var dbContext = CreateFavoritesDb();
        var museums = PoiCategory.Create("Museum", null);
        var hotels = PoiCategory.Create("Hotel", null);
        dbContext.PoiCategories.AddRange(museums, hotels);
        await dbContext.SaveChangesAsync();

        var museum = CreatePlanningReadyPoi(museums, "Cham Museum", 16.043m, 108.222m);
        var hotel = CreatePlanningReadyPoi(hotels, "Muong Thanh Hotel", 16.050m, 108.240m);
        var notReady = CreatePoi(museums, "Unverified POI", 16.044m, 108.223m);
        var inactive = CreatePlanningReadyPoi(museums, "Closed Museum", 16.045m, 108.224m);
        inactive.TryDeactivate(SeedTime);
        dbContext.PointsOfInterest.AddRange(museum, hotel, notReady, inactive);
        await dbContext.SaveChangesAsync();
        dbContext.PoiFavorites.AddRange(
            PoiFavorite.Create(CurrentTravelerId, museum.Id, SeedTime),
            PoiFavorite.Create(CurrentTravelerId, hotel.Id, SeedTime),
            PoiFavorite.Create(CurrentTravelerId, notReady.Id, SeedTime),
            PoiFavorite.Create(CurrentTravelerId, inactive.Id, SeedTime));
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext, CurrentTravelerId).Handle(
            new SearchSelectablePoisQuery(null, null, null, null, 1, 20, ExcludeAccommodation: true, FavoritesOnly: true),
            CancellationToken.None);

        result.Value.Items.Select(item => item.Name).Should().Equal("Cham Museum");
        // The favorites list shows active places only, so an inactive one is not "hidden" here.
        result.Value.HiddenFavoriteCount.Should().Be(2);
    }

    [Fact]
    public async Task Handle_FavoritesOnlyWithLocationButNoRadius_SortsByDistanceWithoutARadiusLimit()
    {
        await using var dbContext = CreateFavoritesDb();
        var category = PoiCategory.Create("Museum", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();

        var baNa = CreatePlanningReadyPoi(category, "Ba Na Hills", 15.995m, 107.996m);
        var dragonBridge = CreatePlanningReadyPoi(category, "Dragon Bridge", 16.061m, 108.227m);
        var hoiAn = CreatePlanningReadyPoi(category, "Hoi An Ancient Town", 15.877m, 108.326m);
        dbContext.PointsOfInterest.AddRange(baNa, dragonBridge, hoiAn);
        await dbContext.SaveChangesAsync();
        dbContext.PoiFavorites.AddRange(
            PoiFavorite.Create(CurrentTravelerId, baNa.Id, SeedTime),
            PoiFavorite.Create(CurrentTravelerId, dragonBridge.Id, SeedTime),
            PoiFavorite.Create(CurrentTravelerId, hoiAn.Id, SeedTime));
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext, CurrentTravelerId).Handle(
            new SearchSelectablePoisQuery(null, 16.060m, 108.225m, null, 1, 20, FavoritesOnly: true),
            CancellationToken.None);

        result.Value.Items.Select(item => item.Name)
            .Should().Equal("Dragon Bridge", "Hoi An Ancient Town", "Ba Na Hills");
    }

    [Fact]
    public async Task Handle_WithoutFavoritesOnly_DoesNotReportHiddenFavorites()
    {
        await using var dbContext = CreateFavoritesDb();

        var result = await CreateHandler(dbContext, CurrentTravelerId).Handle(
            new SearchSelectablePoisQuery(null, null, null, null, 1, 20),
            CancellationToken.None);

        result.Value.HiddenFavoriteCount.Should().BeNull();
    }

    [Fact]
    public async Task Handle_FavoritesOnlyWithoutSignedInUser_ReturnsAnEmptyPage()
    {
        await using var dbContext = CreateFavoritesDb();
        var category = PoiCategory.Create("Museum", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();
        var poi = CreatePlanningReadyPoi(category, "Cham Museum", 16.043m, 108.222m);
        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        dbContext.PoiFavorites.Add(PoiFavorite.Create(CurrentTravelerId, poi.Id, SeedTime));
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext).Handle(
            new SearchSelectablePoisQuery(null, null, null, null, 1, 20, FavoritesOnly: true),
            CancellationToken.None);

        result.Value.Items.Should().BeEmpty();
        result.Value.TotalCount.Should().Be(0);
    }

    [Theory]
    [InlineData("2026-12-28", true, null, null)] // Monday: the museum rests.
    [InlineData("2026-12-29", false, "08:00", "16:30")] // Tuesday: open.
    public async Task Handle_WithVisitDate_ReportsTheHoursOfThatDayNotToday(
        string visitDate,
        bool expectedClosed,
        string? expectedOpen,
        string? expectedClose)
    {
        await using var dbContext = TestDbContext.Create();
        var category = PoiCategory.Create("Museum", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();

        var poi = CreatePoi(category, "Military Zone 5 Museum", 16.043m, 108.222m);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/mz5", SeedTime);
        for (byte day = 0; day <= 6; day++)
        {
            poi.AddOpeningHour(day == (byte)DayOfWeek.Monday
                ? PoiOpeningHour.Create(day, null, null, true)
                : PoiOpeningHour.Create(day, new TimeOnly(8, 0), new TimeOnly(16, 30), false));
        }

        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();

        var result = await CreateHandler(dbContext).Handle(
            new SearchSelectablePoisQuery(null, null, null, null, 1, 20, VisitDate: DateOnly.Parse(visitDate)),
            CancellationToken.None);

        var item = result.Value.Items.Should().ContainSingle().Subject;
        item.IsClosedToday.Should().Be(expectedClosed);
        item.TodayOpenTime.Should().Be(expectedOpen is null ? null : TimeOnly.Parse(expectedOpen));
        item.TodayCloseTime.Should().Be(expectedClose is null ? null : TimeOnly.Parse(expectedClose));
    }

    private const long CurrentTravelerId = 41;
    private const long OtherTravelerId = 42;

    // TestDbContext has no favorites table; the real context on the in-memory provider does.
    private static ApplicationDbContext CreateFavoritesDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static SearchSelectablePoisQueryHandler CreateHandler(
        IApplicationDbContext dbContext,
        long? userId = null) =>
        new(dbContext, new FixedCurrentUser(userId));

    private sealed class FixedCurrentUser(long? userId) : ICurrentUserService
    {
        public long? UserId => userId;

        public string? Role => userId.HasValue ? "Traveler" : null;
    }

    private static PointOfInterest CreatePlanningReadyPoi(
        PoiCategory category,
        string name,
        decimal latitude,
        decimal longitude)
    {
        var poi = CreatePoi(category, name, latitude, longitude);
        poi.ConfigurePlanningMetadata(50_000m, "https://example.com/" + Uri.EscapeDataString(name), SeedTime);
        poi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(7, 0), new TimeOnly(21, 0), false));
        return poi;
    }

    private static PointOfInterest CreatePoi(
        PoiCategory category,
        string name,
        decimal latitude,
        decimal longitude) =>
        PointOfInterest.Create(
            category,
            name,
            latitude,
            longitude,
            1,
            SeedTime);

    private static readonly DateTimeOffset SeedTime =
        new(2026, 9, 14, 0, 0, 0, TimeSpan.Zero);
}