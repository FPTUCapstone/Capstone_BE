using MediatR;

using Microsoft.Extensions.Caching.Memory;

using Moq;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Cities;
using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Cities;

public sealed class NearbyPoiCityTests
{
    [Fact]
    public async Task ReturnsNearestSupportedCityWithinLimit()
    {
        var sender = new Mock<ISender>();
        var cities = new List<PoiCityDto>
        {
            new("Hanoi", 10, 21.03m, 105.83m),
            new("Da Nang", 5, 16.06m, 108.22m),
        };
        sender.Setup(x => x.Send(It.IsAny<GetPoiCitiesQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success<IReadOnlyList<PoiCityDto>>(cities));
        var handler = new GetNearbyPoiCityQueryHandler(sender.Object);
        var result = await handler.Handle(new GetNearbyPoiCityQuery(21.04m, 105.84m), default);
        Assert.Equal("Hanoi", result.Value?.City);
        var distant = await handler.Handle(new GetNearbyPoiCityQuery(0m, 0m), default);
        Assert.Null(distant.Value);
    }

    [Fact]
    public async Task PrefersNearestActivePoiCityOverCityCentroidNearBoundary()
    {
        var sender = new Mock<ISender>();
        var cities = new List<PoiCityDto>
        {
            new("Đà Nẵng", 2288, 16.0900m, 108.1800m),
            new("Hội An", 227, 15.8801m, 108.3380m),
        };
        sender.Setup(x => x.Send(It.IsAny<GetPoiCitiesQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success<IReadOnlyList<PoiCityDto>>(cities));

        using var cache = new MemoryCache(new MemoryCacheOptions());
        IReadOnlyList<CachedPoiEntry> catalog =
        [
            CreateCatalogEntry(1, "Ngũ Hành Sơn", "Đà Nẵng", 15.9775m, 108.2636m),
            CreateCatalogEntry(2, "Phố cổ Hội An", "Hội An", 15.8801m, 108.3380m),
        ];
        cache.Set(PoiCatalogCache.ActiveCatalogKey, catalog);

        var handler = new GetNearbyPoiCityQueryHandler(sender.Object, cache: cache);

        var result = await handler.Handle(new GetNearbyPoiCityQuery(15.9688m, 108.2608m), default);
        Assert.Equal("Đà Nẵng", result.Value?.City);
    }

    [Fact]
    public void RejectsInvalidCoordinates()
    {
        var validator = new GetNearbyPoiCityQueryValidator();
        Assert.False(validator.Validate(new GetNearbyPoiCityQuery(91m, 181m)).IsValid);
        Assert.True(validator.Validate(new GetNearbyPoiCityQuery(90m, -180m)).IsValid);
    }

    private static CachedPoiEntry CreateCatalogEntry(
        long id,
        string name,
        string city,
        decimal latitude,
        decimal longitude) =>
        new(
            Id: id,
            Name: name,
            LowerName: name.ToLowerInvariant(),
            NormalizedName: name.ToLowerInvariant(),
            NameLowerWords: [],
            NameAsciiWords: [],
            CategoryId: 1,
            CategoryName: "Culture",
            LowerCategory: "culture",
            NormalizedCategory: "culture",
            CategoryLowerWords: [],
            CategoryAsciiWords: [],
            Address: city,
            LowerAddress: city.ToLowerInvariant(),
            NormalizedAddress: city.ToLowerInvariant(),
            AddressLowerWords: [],
            AddressAsciiWords: [],
            City: city,
            Latitude: latitude,
            Longitude: longitude,
            IndoorOutdoor: IndoorOutdoorType.Outdoor,
            AverageVisitDurationMinutes: 60,
            HasShelter: false,
            EstimatedVisitCost: null,
            VerifiedAtUtc: null,
            ScenicScore: null,
            PhotoRating: null,
            Tags: [],
            TagLowerWords: [],
            TagAsciiWords: [],
            ThumbnailUrl: null,
            OpeningHours: [],
            LowerKnownAs: [],
            AsciiKnownAs: []);
}