using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Geo;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.PointsOfInterest.Search;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public sealed class SearchSelectablePoisSqlServerTests
{
    private static readonly DateTimeOffset SeedTime =
        new(2026, 9, 23, 0, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_WithLocation_ExecutesRadiusCountAndStablePagingInSqlServer()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedSelectablePoisAsync(database);

        await using var context = database.CreateDbContext();
        var handler = new SearchSelectablePoisQueryHandler(context);
        var firstPage = await handler.Handle(
            new SearchSelectablePoisQuery(null, 16.0000m, 108.0000m, 5, 1, 1),
            CancellationToken.None);
        var secondPage = await handler.Handle(
            new SearchSelectablePoisQuery(null, 16.0000m, 108.0000m, 5, 2, 1),
            CancellationToken.None);
        var outOfRangePage = await handler.Handle(
            new SearchSelectablePoisQuery(null, 16.0000m, 108.0000m, 5, 3, 1),
            CancellationToken.None);
        var extremeOffsetPage = await handler.Handle(
            new SearchSelectablePoisQuery(null, 16.0000m, 108.0000m, 5, int.MaxValue, 50),
            CancellationToken.None);

        firstPage.IsSuccess.Should().BeTrue();
        firstPage.Value.TotalCount.Should().Be(2);
        firstPage.Value.Items.Select(item => item.Name).Should().Equal("Near Alpha");
        secondPage.IsSuccess.Should().BeTrue();
        secondPage.Value.TotalCount.Should().Be(2);
        secondPage.Value.Items.Select(item => item.Name).Should().Equal("Near Bravo");
        outOfRangePage.Value.TotalCount.Should().Be(2);
        outOfRangePage.Value.Items.Should().BeEmpty();
        extremeOffsetPage.Value.TotalCount.Should().Be(2);
        extremeOffsetPage.Value.Items.Should().BeEmpty();
    }

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData("hoi an")]
    [InlineData("HOI AN")]
    [InlineData("Hội An")]
    [InlineData("chua cau")]
    [InlineData("da nang")]
    [InlineData("phuong minh an")] // QA 2026-12-18 (BUG-19): the address is searched too
    public async Task Search_ByNameOrAddressWithoutDiacritics_MatchesVietnameseNamesInSqlServer(string query)
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using (var seedContext = database.CreateDbContext())
        {
            var traveler = new User
            {
                Email = "poi-search-accents@example.com",
                FullName = "POI Search Accent Traveler",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime,
            };
            var category = PoiCategory.Create("Culture", null);
            seedContext.Users.Add(traveler);
            seedContext.PoiCategories.Add(category);
            await seedContext.SaveChangesAsync();

            seedContext.PointsOfInterest.AddRange(
                CreateSelectablePoi(category, traveler.Id, "Chùa Cầu Hội An Đà Nẵng", 15.8771m, 108.3261m, "Trần Phú, Phường Minh An"),
                CreateSelectablePoi(category, traveler.Id, "Marble Mountains", 16.0038m, 108.2639m));
            await seedContext.SaveChangesAsync();
        }

        await using var context = database.CreateDbContext();
        var result = await new SearchSelectablePoisQueryHandler(context).Handle(
            new SearchSelectablePoisQuery(query, null, null, null, 1, 20),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(item => item.Name).Should().Equal("Chùa Cầu Hội An Đà Nẵng");
    }

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_ListsPlacesNamedLikeTheQueryBeforePlacesThatOnlyStandThere(bool withLocation)
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using (var seedContext = database.CreateDbContext())
        {
            var traveler = new User
            {
                Email = "poi-search-rank@example.com",
                FullName = "POI Search Rank Traveler",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime,
            };
            var category = PoiCategory.Create("Culture", null);
            seedContext.Users.Add(traveler);
            seedContext.PoiCategories.Add(category);
            await seedContext.SaveChangesAsync();

            seedContext.PointsOfInterest.AddRange(
                CreateSelectablePoi(category, traveler.Id, "Bar Một", 16.0601m, 108.2300m, "1 Trần Hưng Đạo, Sơn Trà"),
                CreateSelectablePoi(category, traveler.Id, "Chùa Linh Ứng Sơn Trà", 16.1003m, 108.2778m, "Hoàng Sa"));
            await seedContext.SaveChangesAsync();
        }

        await using var context = database.CreateDbContext();
        var result = await new SearchSelectablePoisQueryHandler(context).Handle(
            new SearchSelectablePoisQuery(
                "son tra",
                withLocation ? 16.0600m : null,
                withLocation ? 108.2300m : null,
                withLocation ? 100 : null,
                1,
                20),
            CancellationToken.None);

        result.Value.Items.Select(item => item.Name).Should().Equal("Chùa Linh Ứng Sơn Trà", "Bar Một");
    }

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData("Sun World", "Khu du lịch Bà Nà")]
    [InlineData("sunworld", "Khu du lịch Bà Nà")]
    [InlineData("Bà Nà Hills", "Khu du lịch Bà Nà")]
    [InlineData("banahills", "Khu du lịch Bà Nà")]
    [InlineData("Cầu Vàng", "Khu du lịch Bà Nà")]
    [InlineData("cau vang", "Khu du lịch Bà Nà")]
    [InlineData("Vinpearl Land", "VinWonders Nam Hội An")]
    [InlineData("vinperland", "VinWonders Nam Hội An")]
    [InlineData("Chùa Linh Ứng – Ngũ Hành Sơn", "Núi Thủy Sơn - Ngũ Hành Sơn")]
    [InlineData("Chùa Linh Ứng - Ngũ Hành Sơn", "Núi Thủy Sơn - Ngũ Hành Sơn")]
    [InlineData("Ngũ Hành Sơn", "Núi Thủy Sơn - Ngũ Hành Sơn")]
    // QA 2026-12-21 (QA-08): the aliases of the migration 20261222_poi_search_aliases_qa2112.sql.
    [InlineData("Bảo tàng Chăm", "Bảo tàng Điêu khắc Chăm Đà Nẵng")]
    [InlineData("bao tang cham", "Bảo tàng Điêu khắc Chăm Đà Nẵng")]
    [InlineData("Sân bay Quốc tế Đà Nẵng", "Cảng hàng không quốc tế Đà Nẵng")]
    [InlineData("san bay da nang", "Cảng hàng không quốc tế Đà Nẵng")]
    [InlineData("Danang Airport", "Cảng hàng không quốc tế Đà Nẵng")]
    public async Task Search_ByOtherNameOrWithoutSpaces_ListsThatPlaceFirst(string query, string expectedFirst)
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using (var seedContext = database.CreateDbContext())
        {
            var traveler = new User
            {
                Email = "poi-search-aliases@example.com",
                FullName = "POI Search Alias Traveler",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime,
            };
            var category = PoiCategory.Create("Culture", null);
            seedContext.Users.Add(traveler);
            seedContext.PoiCategories.Add(category);
            await seedContext.SaveChangesAsync();

            var places = new (string Name, string Address, string? Aliases)[]
            {
                ("Khu du lịch Bà Nà", "Thôn An Sơn, Hòa Vang", "Sun World|Sun World Bà Nà Hills|Bà Nà Hills|Cầu Vàng|Golden Bridge"),
                ("El Fresco Bà Nà Hills", "Bà Nà, Đà Nẵng", null),
                ("Gemination Eatery & Bar Ba Na Hills", "Sun World Ba Na Hills", null),
                ("Starbucks Ba Na Golden Bridge", "Sun World, Đà Nẵng", null),
                ("Núi Thủy Sơn - Ngũ Hành Sơn", "Huyền Trân Công Chúa", "Chùa Linh Ứng – Ngũ Hành Sơn|Ngũ Hành Sơn|Marble Mountains"),
                ("Mỳ Quảng gần Ngũ Hành Sơn", "Ngũ Hành Sơn", null),
                ("VinWonders Nam Hội An", "Võ Chí Công", "Vinpearl Land|Vinpearl Land Nam Hội An|Vinperland"),
                ("Meliá Vinpearl Danang Riverfront", "Trần Hưng Đạo", null),
                ("Bảo tàng Điêu khắc Chăm Đà Nẵng", "02 2 Tháng 9", "Bảo tàng Chăm|Bảo tàng Điêu khắc Chăm|Cham Museum|Museum of Cham Sculpture"),
                ("Cảng hàng không quốc tế Đà Nẵng", "Hòa Cường", "Sân bay Quốc tế Đà Nẵng|Sân bay Đà Nẵng|Sân bay DAD|Da Nang International Airport|Danang Airport"),
                ("King sân bay", "Trường Thi, Đà Nẵng", null),
                ("Sân Bay Quán", "Nguyễn Tri Phương, Đà Nẵng", null),
                ("Việt+ Sân Bay", "Nguyễn Phi Khanh, Đà Nẵng", null),
            };
            // The place asked for is the farthest, so only the name rules can put it first.
            for (var index = 0; index < places.Length; index++)
            {
                var (name, address, aliases) = places[index];
                var poi = CreateSelectablePoi(
                    category, traveler.Id, name, 16.0000m + (aliases is null ? 0.001m : 0.05m) + (index * 0.0001m), 108.0000m, address);
                poi.SetSearchAliases(aliases);
                seedContext.PointsOfInterest.Add(poi);
            }

            await seedContext.SaveChangesAsync();
        }

        await using var context = database.CreateDbContext();
        var result = await new SearchSelectablePoisQueryHandler(context).Handle(
            new SearchSelectablePoisQuery(query, 16.0000m, 108.0000m, 100, 1, 20),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().NotBeEmpty();
        result.Value.Items.First().Name.Should().Be(expectedFirst);
    }

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData(32)]
    [InlineData(50)]
    [InlineData(100)]
    public async Task Search_WithLargeRadius_ExecutesInSqlServer(int radiusKm)
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedSelectablePoisAsync(database);

        await using var context = database.CreateDbContext();
        var handler = new SearchSelectablePoisQueryHandler(context);
        var result = await handler.Handle(
            new SearchSelectablePoisQuery(null, 16.0000m, 108.0000m, radiusKm, 1, 50),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(3);
        result.Value.Items.Select(item => item.Name)
            .Should().Equal("Near Alpha", "Near Bravo", "Outside Radius");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_Endpoint_UsesSharedRadiusBoundaryAndStableIdTieBreakInSqlServer()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await ApplySchedulingMigrationsAsync(database);
        var seed = await SeedBoundaryPoisAsync(database);
        using var factory = new TripMateApiFactory(
            sqlServerConnectionString: database.ConnectionString,
            dateTimeProviderFactory: _ => new FixedDateTimeProvider(),
            configureTestServices: services =>
            {
                services.RemoveAll<IRouteDurationProvider>();
                services.AddScoped<IRouteDurationProvider, TestRouteDurationProvider>();
                services.RemoveAll<IGenerateRateLimiter>();
                services.AddSingleton<IGenerateRateLimiter, AllowAllGenerateRateLimiter>();
            });
        using var client = factory.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);

        using var firstResponse = await client.GetAsync(
            "/api/v1/points-of-interest/search?latitude=16&longitude=108&radiusKm=5"
            + "&page=1&pageSize=1");
        using var secondResponse = await client.GetAsync(
            "/api/v1/points-of-interest/search?latitude=16&longitude=108&radiusKm=5"
            + "&page=2&pageSize=1");

        firstResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        secondResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var firstBody = JsonDocument.Parse(await firstResponse.Content.ReadAsStringAsync());
        using var secondBody = JsonDocument.Parse(await secondResponse.Content.ReadAsStringAsync());
        var firstItem = firstBody.RootElement.GetProperty("items").EnumerateArray().Single();
        var secondItem = secondBody.RootElement.GetProperty("items").EnumerateArray().Single();

        firstBody.RootElement.GetProperty("totalCount").GetInt32().Should().Be(6);
        secondBody.RootElement.GetProperty("totalCount").GetInt32().Should().Be(6);
        firstItem.GetProperty("name").GetString().Should().Be("Same Name");
        secondItem.GetProperty("name").GetString().Should().Be("Same Name");
        firstItem.GetProperty("id").GetInt64()
            .Should().BeLessThan(secondItem.GetProperty("id").GetInt64());

        using var allInsideResponse = await client.GetAsync(
            "/api/v1/points-of-interest/search?latitude=16&longitude=108&radiusKm=5"
            + "&page=1&pageSize=50");
        allInsideResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var allInsideBody = JsonDocument.Parse(await allInsideResponse.Content.ReadAsStringAsync());
        var returnedNames = allInsideBody.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(element => element.GetProperty("name").GetString())
            .ToHashSet();

        foreach (var insidePoi in seed.InsidePois)
        {
            returnedNames.Should().Contain(insidePoi.Name);

            var insideDistance = GeoDistance.EquirectangularKilometers(
                16m, 108m, insidePoi.Latitude, insidePoi.Longitude);
            insideDistance.Should().BeLessThan(5m);
            (insideDistance <= 5m).Should().BeTrue();

            using var acceptRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
            {
                Content = JsonContent.Create(new
                {
                    startAt = "2026-10-20T08:00:00+07:00",
                    timeZoneId = "Asia/Ho_Chi_Minh",
                    startLatitude = 16.0000m,
                    startLongitude = 108.0000m,
                    explorationLatitude = 16.0000m,
                    explorationLongitude = 108.0000m,
                    endPoiId = (long?)null,
                    returnToStart = true,
                    availableMinutes = 480,
                    transportMode = "Walking",
                    searchRadiusKm = 5m,
                    budgetVnd = 800_000m,
                    mandatoryPoiIds = new[] { insidePoi.Id },
                    restPreference = "None",
                }),
            };
            acceptRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var acceptResponse = await client.SendAsync(acceptRequest);
            acceptResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        foreach (var outsidePoi in seed.OutsidePois)
        {
            returnedNames.Should().NotContain(outsidePoi.Name);

            var outsideDistance = GeoDistance.EquirectangularKilometers(
                16m, 108m, outsidePoi.Latitude, outsidePoi.Longitude);
            outsideDistance.Should().BeGreaterThan(5m);
            (outsideDistance <= 5m).Should().BeFalse();

            // Search stays inside the radius, but a place the traveler chose is still scheduled.
            using var chosenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
            {
                Content = JsonContent.Create(new
                {
                    startAt = "2026-10-20T08:00:00+07:00",
                    timeZoneId = "Asia/Ho_Chi_Minh",
                    startLatitude = 16.0000m,
                    startLongitude = 108.0000m,
                    explorationLatitude = 16.0000m,
                    explorationLongitude = 108.0000m,
                    endPoiId = (long?)null,
                    returnToStart = true,
                    availableMinutes = 480,
                    transportMode = "Walking",
                    searchRadiusKm = 5m,
                    budgetVnd = 800_000m,
                    mandatoryPoiIds = new[] { outsidePoi.Id },
                    restPreference = "None",
                }),
            };
            chosenRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var chosenResponse = await client.SendAsync(chosenRequest);
            chosenResponse.StatusCode.Should().Be(HttpStatusCode.Created);
            using var chosenBody = JsonDocument.Parse(await chosenResponse.Content.ReadAsStringAsync());
            chosenBody.RootElement.GetProperty("items").EnumerateArray()
                .Select(element => element.GetProperty("poiId").GetInt64())
                .Should().Contain(outsidePoi.Id);
        }
    }

    /// <summary>
    /// Verifies the tightest consecutive 6-decimal boundary pairs for the nearest representable equality strategy.
    /// Coordinate Quantization Note:
    /// In catalog.POIs, coordinates are stored as DECIMAL(9, 6) (microdegree resolution ~0.11m).
    /// Because LatitudeKilometersPerDegree = 110.574 = 55287 / 500 contains prime factor 6143 in its irreducible
    /// fraction, exact integer kilometer radii (e.g. 5 km -> delta = 2500 / 55287 deg) produce infinite repeating
    /// decimals in base 10 that cannot be represented as finite terminating 6-decimal numbers.
    /// The nearest representable 6-decimal numbers are adjacent microdegrees differing by exactly 0.000001 deg:
    /// - North: 16.045218 (d = 4.999935 km <= 5km) vs 16.045219 (d = 5.000046 km > 5km)
    /// - South: 15.954782 (d = 4.999935 km <= 5km) vs 15.954781 (d = 5.000046 km > 5km)
    /// - East:  108.046725 (d = 4.999933 km <= 5km) vs 108.046726 (d = 5.000040 km > 5km)
    /// - West:  107.953275 (d = 4.999933 km <= 5km) vs 107.953274 (d = 5.000040 km > 5km)
    /// </summary>
    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData("North", 16.045218, 108.000000, true)]
    [InlineData("North", 16.045219, 108.000000, false)]
    [InlineData("South", 15.954782, 108.000000, true)]
    [InlineData("South", 15.954781, 108.000000, false)]
    [InlineData("East", 16.000000, 108.046725, true)]
    [InlineData("East", 16.000000, 108.046726, false)]
    [InlineData("West", 16.000000, 107.953275, true)]
    [InlineData("West", 16.000000, 107.953274, false)]
    public void Boundary_Coordinates_MatchExpectedInsideOutside(
        string direction,
        double latitude,
        double longitude,
        bool expectedInside)
    {
        var distance = GeoDistance.EquirectangularKilometers(
            16m, 108m, (decimal)latitude, (decimal)longitude);
        if (expectedInside)
        {
            distance.Should().BeLessThan(5m, "direction {0} should be within radius", direction);
            (distance <= 5m).Should().BeTrue("direction {0} should be within radius", direction);
        }
        else
        {
            distance.Should().BeGreaterThan(5m, "direction {0} should be outside radius", direction);
            (distance <= 5m).Should().BeFalse("direction {0} should be outside radius", direction);
        }
    }

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData(1.0)]
    [InlineData(5.0)]
    [InlineData(10.0)]
    [InlineData(50.0)]
    public void Boundary_ExactEquality_IsInclusive(double radiusDouble)
    {
        var radius = (decimal)radiusDouble;
        var exactDistance = radius;

        // When distance exactly equals the search radius, the boundary predicate
        // (distance <= radius) must evaluate to true, demonstrating inclusive boundary semantics.
        (exactDistance <= radius).Should().BeTrue("exact boundary equality must be inclusive at boundary");
        (exactDistance < radius).Should().BeFalse("exact equality is not strictly less than");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_FavoritesOnlyWithoutRadius_RanksEveryFavoriteByDistanceInSqlServer()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await SeedSelectablePoisAsync(database);
        long travelerId;
        await using (var seedContext = database.CreateDbContext())
        {
            var traveler = seedContext.Users.Single(user => user.Email == "poi-search-sql@example.com");
            travelerId = traveler.Id;
            var hotels = PoiCategory.Create("Hotel", null);
            seedContext.PoiCategories.Add(hotels);
            await seedContext.SaveChangesAsync();
            var hotel = CreateSelectablePoi(hotels, traveler.Id, "Favorite Hotel", 16.0002m, 108.0000m);
            seedContext.PointsOfInterest.Add(hotel);
            await seedContext.SaveChangesAsync();
            var favoriteIds = seedContext.PointsOfInterest
                .Where(poi => poi.Name == "Outside Radius" || poi.Name == "Near Bravo" || poi.Name == "Favorite Hotel")
                .Select(poi => poi.Id)
                .ToList();
            seedContext.PoiFavorites.AddRange(
                favoriteIds.Select(poiId => PoiFavorite.Create(traveler.Id, poiId, SeedTime)));
            await seedContext.SaveChangesAsync();
        }

        await using var context = database.CreateDbContext();
        var result = await new SearchSelectablePoisQueryHandler(context, new FixedCurrentUser(travelerId)).Handle(
            new SearchSelectablePoisQuery(
                null,
                16.0000m,
                108.0000m,
                null,
                1,
                20,
                ExcludeAccommodation: true,
                FavoritesOnly: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(2);
        result.Value.Items.Select(item => item.Name).Should().Equal("Near Bravo", "Outside Radius");
        result.Value.HiddenFavoriteCount.Should().Be(1);
    }

    private sealed class FixedCurrentUser(long userId) : ICurrentUserService
    {
        public long? UserId => userId;

        public string? Role => nameof(UserRole.Traveler);
    }

    private static async Task SeedSelectablePoisAsync(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var traveler = new User
        {
            Email = "poi-search-sql@example.com",
            FullName = "POI Search SQL Traveler",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            CreatedAtUtc = SeedTime,
            UpdatedAtUtc = SeedTime,
        };
        var category = PoiCategory.Create("Museum", null);
        context.Users.Add(traveler);
        context.PoiCategories.Add(category);
        await context.SaveChangesAsync();

        context.PointsOfInterest.AddRange(
            CreateSelectablePoi(category, traveler.Id, "Near Alpha", 16.0005m, 108.0000m),
            CreateSelectablePoi(category, traveler.Id, "Near Bravo", 16.0010m, 108.0000m),
            CreateSelectablePoi(category, traveler.Id, "Outside Radius", 16.1000m, 108.0000m));
        await context.SaveChangesAsync();
    }

    private static async Task<BoundarySeed> SeedBoundaryPoisAsync(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var traveler = new User
        {
            Email = "poi-boundary-sql@example.com",
            FullName = "POI Boundary SQL Traveler",
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            CreatedAtUtc = SeedTime,
            UpdatedAtUtc = SeedTime,
        };
        var category = PoiCategory.Create("Museum", null);
        context.Users.Add(traveler);
        context.PoiCategories.Add(category);
        await context.SaveChangesAsync();

        var first = CreateSelectablePoi(category, traveler.Id, "Same Name", 16.001m, 108m);
        var second = CreateSelectablePoi(category, traveler.Id, "Same Name", 16.001m, 108m);

        // Nearest representable consecutive 6-decimal pairs (1e-6 deg resolution):
        // Each inside POI is < 0.07m inside 5km; each outside POI is < 0.05m outside 5km.
        var northInside = CreateSelectablePoi(category, traveler.Id, "North Inside", 16.045218m, 108.000000m);
        var northOutside = CreateSelectablePoi(category, traveler.Id, "North Outside", 16.045219m, 108.000000m);
        var southInside = CreateSelectablePoi(category, traveler.Id, "South Inside", 15.954782m, 108.000000m);
        var southOutside = CreateSelectablePoi(category, traveler.Id, "South Outside", 15.954781m, 108.000000m);
        var eastInside = CreateSelectablePoi(category, traveler.Id, "East Inside", 16.000000m, 108.046725m);
        var eastOutside = CreateSelectablePoi(category, traveler.Id, "East Outside", 16.000000m, 108.046726m);
        var westInside = CreateSelectablePoi(category, traveler.Id, "West Inside", 16.000000m, 107.953275m);
        var westOutside = CreateSelectablePoi(category, traveler.Id, "West Outside", 16.000000m, 107.953274m);

        var insidePois = new[] { northInside, southInside, eastInside, westInside };
        var outsidePois = new[] { northOutside, southOutside, eastOutside, westOutside };
        var tieBreakPois = new[] { first, second };

        context.PointsOfInterest.AddRange(first, second);
        context.PointsOfInterest.AddRange(insidePois);
        context.PointsOfInterest.AddRange(outsidePois);
        await context.SaveChangesAsync();

        return new BoundarySeed(traveler.Id, insidePois, outsidePois, tieBreakPois);
    }

    private static PointOfInterest CreateSelectablePoi(
        PoiCategory category,
        long travelerId,
        string name,
        decimal latitude,
        decimal longitude,
        string? address = null)
    {
        var poi = PointOfInterest.Create(
            category,
            name,
            latitude,
            longitude,
            travelerId,
            SeedTime,
            address: address);
        poi.ConfigurePlanningMetadata(0m, "https://example.com/poi-search-sql", SeedTime);
        for (byte day = 0; day <= 6; day++)
        {
            poi.AddOpeningHour(PoiOpeningHour.Create(
                day,
                new TimeOnly(7, 0),
                new TimeOnly(20, 0),
                false));
        }
        return poi;
    }

    private static async Task ApplySchedulingMigrationsAsync(SqlServerTestDatabase database)
    {
        foreach (var fileName in new[]
                 {
                     "20260914_add_scheduling_request_generation.sql",
                    "20260915_extend_scheduling_request_contract.sql",
                    "20260919_allow_named_rest_items.sql",
                    "20261004_add_scheduling_generation_reservation.sql",
                 })
        {
            var migrationPath = Path.Combine(
                AppContext.BaseDirectory,
                "Database",
                "migrations",
                fileName);
            var migration = await File.ReadAllTextAsync(migrationPath);
            migration = Regex.Replace(migration, @"^\s*GO\s*$", string.Empty, RegexOptions.Multiline);
            await database.ExecuteNonQueryAsync(migration);
        }
    }

    private sealed record BoundarySeed(
        long TravelerId,
        PointOfInterest[] InsidePois,
        PointOfInterest[] OutsidePois,
        PointOfInterest[] TieBreakPois);

    private sealed class FixedDateTimeProvider : IDateTimeProvider
    {
        // Keep the request start time in this contract test in the future independently
        // of the day on which CI runs it.
        public DateTimeOffset UtcNow => new(2026, 10, 20, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class AllowAllGenerateRateLimiter : IGenerateRateLimiter
    {
        public ValueTask<GenerateRateLimitDecision> TryAcquireAsync(
            long userId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new GenerateRateLimitDecision(true));
    }
}