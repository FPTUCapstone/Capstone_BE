using FluentAssertions;

using Moq;

using TripMate.Application.Features.CommercialServices.Stays;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Stays;

/// <summary>GET /api/v1/stays with lat/lng/radiusKm: public stays around the traveler, nearest first.</summary>
public sealed class StayNearbyCatalogTests
{
    // The traveler stands in Đà Nẵng city centre.
    private const decimal HereLatitude = 16.0544m;
    private const decimal HereLongitude = 108.2022m;

    private static StayInquiryHandler Handler(TestDbContext db) =>
        new(db, new FakeCurrentUserService(), new FakeDateTimeProvider(), Mock.Of<IServiceProviderRequestLock>());

    private static async Task<Dictionary<string, long>> SeedAsync(TestDbContext db)
    {
        var hotel = PoiCategory.Create("Hotel", null);
        db.PoiCategories.Add(hotel);
        var pois = new Dictionary<string, PointOfInterest>
        {
            ["SongHan"] = PointOfInterest.Create(hotel, "Khách sạn Sông Hàn", 16.0600m, 108.2100m, 1, DateTimeOffset.UtcNow),
            ["MyKhe"] = PointOfInterest.Create(hotel, "Căn hộ Mỹ Khê", 16.0580m, 108.2450m, 1, DateTimeOffset.UtcNow),
            ["HoiAn"] = PointOfInterest.Create(hotel, "Homestay Hội An", 15.8801m, 108.3380m, 1, DateTimeOffset.UtcNow),
            ["Hue"] = PointOfInterest.Create(hotel, "Khách sạn Huế", 16.4637m, 107.5909m, 1, DateTimeOffset.UtcNow),
        };
        db.PointsOfInterest.AddRange(pois.Values);
        await db.SaveChangesAsync();
        return pois.ToDictionary(pair => pair.Key, pair => pair.Value.Id);
    }

    private static ListStayFacilities Near(decimal? latitude, decimal? longitude, decimal? radiusKm,
        string? query = null, long? beforeId = null) =>
        new(ItineraryId: null, Query: query, BeforeId: beforeId, Provider: false,
            Near: new StayNearbyOrigin(latitude, longitude, radiusKm));

    [Fact]
    public async Task Returns_stays_inside_the_radius_nearest_first_with_their_distance()
    {
        await using var db = TestDbContext.Create();
        var ids = await SeedAsync(db);

        var result = await Handler(db).Handle(Near(HereLatitude, HereLongitude, 20m), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Select(item => item.PoiId).Should().Equal(ids["SongHan"], ids["MyKhe"]);
        result.Value![0].DistanceKm.Should().BeInRange(0.9m, 1.2m);
        result.Value![1].DistanceKm.Should().BeInRange(4.3m, 4.8m);
    }

    [Fact]
    public async Task Uses_a_5_km_radius_when_none_is_given()
    {
        await using var db = TestDbContext.Create();
        var ids = await SeedAsync(db);

        var result = await Handler(db).Handle(Near(HereLatitude, HereLongitude, null), CancellationToken.None);

        result.Value!.Select(item => item.PoiId).Should().Equal(ids["SongHan"], ids["MyKhe"]);

        var tight = await Handler(db).Handle(Near(HereLatitude, HereLongitude, 2m), CancellationToken.None);
        tight.Value!.Select(item => item.PoiId).Should().Equal(ids["SongHan"]);
    }

    [Fact]
    public async Task Combines_the_keyword_with_the_location()
    {
        await using var db = TestDbContext.Create();
        var ids = await SeedAsync(db);

        var result = await Handler(db).Handle(Near(HereLatitude, HereLongitude, 20m, query: "Mỹ Khê"), CancellationToken.None);

        result.Value!.Select(item => item.PoiId).Should().Equal(ids["MyKhe"]);
    }

    [Fact]
    public async Task Without_a_location_the_catalog_is_unchanged_and_has_no_distance()
    {
        await using var db = TestDbContext.Create();
        var ids = await SeedAsync(db);

        var result = await Handler(db).Handle(
            new ListStayFacilities(ItineraryId: null, Query: null, BeforeId: null, Provider: false), CancellationToken.None);

        result.Value!.Select(item => item.PoiId).Should().Equal(ids.Values.OrderByDescending(id => id));
        result.Value!.Should().OnlyContain(item => item.DistanceKm == null);
    }

    [Theory]
    [InlineData(16.05, null, null)]
    [InlineData(null, 108.2, 5.0)]
    [InlineData(91.0, 108.2, null)]
    [InlineData(16.05, 181.0, null)]
    [InlineData(16.05, 108.2, 0.0)]
    [InlineData(16.05, 108.2, 20.5)]
    public async Task Rejects_incomplete_or_out_of_range_location(double? latitude, double? longitude, double? radiusKm)
    {
        await using var db = TestDbContext.Create();

        var result = await Handler(db).Handle(
            Near((decimal?)latitude, (decimal?)longitude, (decimal?)radiusKm), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("Stay.InvalidInput");
    }

    [Fact]
    public async Task Rejects_a_paging_cursor_together_with_a_location()
    {
        await using var db = TestDbContext.Create();

        var result = await Handler(db).Handle(Near(HereLatitude, HereLongitude, 5m, beforeId: 10), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("Stay.InvalidInput");
    }
}