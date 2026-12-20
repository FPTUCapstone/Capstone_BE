using FluentAssertions;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Moq;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.PointsOfInterest.Categories;
using TripMate.Application.Features.PointsOfInterest.Cities;
using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Explore;

public sealed class PoiSearchMatcherTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 9, 8, 2, 30, 0, TimeSpan.Zero);

    [Theory]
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
    public async Task Search_ByOtherNameOrWithoutSpaces_RanksThatPlaceFirst(string query, string expectedFirst)
    {
        await using var db = TestDbContext.Create();
        var category = PoiCategory.Create("Culture", null);
        db.PoiCategories.Add(category);
        await db.SaveChangesAsync();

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
        };
        foreach (var (name, address, aliases) in places)
        {
            var poi = PointOfInterest.Create(category, name, 16.060m, 108.210m, 1, Now, address);
            poi.SetSearchAliases(aliases);
            db.PointsOfInterest.Add(poi);
        }

        await db.SaveChangesAsync();

        var handler = new ExplorePoisQueryHandler(db, new FixedClock(Now), NullLogger<ExplorePoisQueryHandler>.Instance);
        var result = await handler.Handle(new ExplorePoisQuery { Search = query }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().NotBeEmpty();
        result.Value.Items.First().Name.Should().Be(expectedFirst);
    }

    [Fact]
    public async Task Search_WithVietnameseDiacritics_ChoMatchesMarketsAndExcludesFalsePositives()
    {
        await using var db = TestDbContext.Create();
        var shopping = PoiCategory.Create("Shopping", null);
        var food = PoiCategory.Create("Food & Drink", null);
        var transport = PoiCategory.Create("Transport", null);
        db.PoiCategories.AddRange(shopping, food, transport);
        await db.SaveChangesAsync();

        var choHan = PointOfInterest.Create(shopping, "Chợ Hàn", 16.068m, 108.224m, 1, Now, "119 Trần Phú, Hải Châu, Đà Nẵng");
        var choCon = PointOfInterest.Create(shopping, "Chợ Cồn", 16.069m, 108.214m, 1, Now, "290 Hùng Vương, Đà Nẵng");
        var buffet = PointOfInterest.Create(food, "Bếp Cỏ Thơm - Cơm Buffet - Chọn món", 16.050m, 108.200m, 1, Now, "67 Ngô Văn Sở, Đà Nẵng");
        var rental = PointOfInterest.Create(transport, "Cho thuê xe máy Anh Vũ", 16.055m, 108.210m, 1, Now, "36 Nguyễn Hữu Thọ, Đà Nẵng");
        var chaoCho = PointOfInterest.Create(food, "Cháo Chờ", 16.060m, 108.215m, 1, Now, "Đà Nẵng");
        db.PointsOfInterest.AddRange(choHan, choCon, buffet, rental, chaoCho);
        await db.SaveChangesAsync();

        var handler = new ExplorePoisQueryHandler(db, new FixedClock(Now), NullLogger<ExplorePoisQueryHandler>.Instance);
        var result = await handler.Handle(new ExplorePoisQuery { Search = "chợ", Sort = ExplorePoisQuery.SortPopular }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(x => x.Name).Should().BeEquivalentTo(["Chợ Hàn", "Chợ Cồn"]);
    }

    [Fact]
    public async Task Search_UnaccentedMultiWord_MatchesAccentedNameAndExcludesNoise()
    {
        await using var db = TestDbContext.Create();
        var shopping = PoiCategory.Create("Shopping", null);
        var food = PoiCategory.Create("Food & Drink", null);
        var transport = PoiCategory.Create("Transport", null);
        db.PoiCategories.AddRange(shopping, food, transport);
        await db.SaveChangesAsync();

        db.PointsOfInterest.AddRange(
            PointOfInterest.Create(shopping, "Chợ Hàn", 16.068m, 108.224m, 1, Now, "119 Trần Phú, Đà Nẵng"),
            PointOfInterest.Create(transport, "Cho thuê xe máy Anh Vũ", 16.055m, 108.210m, 1, Now, "Đà Nẵng"),
            PointOfInterest.Create(food, "Bếp Cỏ Thơm - Chọn món", 16.050m, 108.200m, 1, Now, "Đà Nẵng"));
        await db.SaveChangesAsync();

        var handler = new ExplorePoisQueryHandler(db, new FixedClock(Now), NullLogger<ExplorePoisQueryHandler>.Instance);
        var result = await handler.Handle(new ExplorePoisQuery { Search = "cho han" }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().ContainSingle(x => x.Name == "Chợ Hàn");
    }

    [Fact]
    public async Task Search_RanksNameMatchAboveAddressMatchEvenWhenTravelerPrefersFood()
    {
        await using var db = TestDbContext.Create();
        var shopping = PoiCategory.Create("Shopping", null);
        var food = PoiCategory.Create("Food & Drink", null);
        db.PoiCategories.AddRange(shopping, food);
        await db.SaveChangesAsync();

        var choHan = PointOfInterest.Create(shopping, "Chợ Hàn", 16.068m, 108.224m, 1, Now, "119 Trần Phú, Đà Nẵng");
        choHan.SetCity("Đà Nẵng");
        var bunBoChoCon = PointOfInterest.Create(food, "Quán Bún Bò Chợ Cồn", 16.069m, 108.214m, 1, Now, "Hùng Vương, Đà Nẵng");
        bunBoChoCon.SetCity("Đà Nẵng");
        var nearMarket = PointOfInterest.Create(food, "Quán Ăn Ngon", 16.068m, 108.225m, 1, Now, "Đường gần Chợ Hàn, Đà Nẵng");
        nearMarket.SetCity("Đà Nẵng");
        db.PointsOfInterest.AddRange(choHan, bunBoChoCon, nearMarket);
        db.TravelerProfiles.Add(TravelerProfile.Create(42, "[\"food & drink\"]", Now));
        await db.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var discover = new DiscoverPoisQueryHandler(
            db,
            new FixedClock(Now),
            NullLogger<ExplorePoisQueryHandler>.Instance,
            cache,
            new PersonalBehaviorFeatureAggregator(db, cache),
            Options.Create(new PersonalizationRankingOptions()));

        var result = await discover.Handle(
            new DiscoverPoisQuery(
                42,
                new ExplorePoisQuery { City = "Đà Nẵng", Search = "chợ", Sort = ExplorePoisQuery.SortPopular },
                DiscoverPoisQuery.FeedPersonalized,
                null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Select(x => x.Name).Should().ContainInOrder(
            "Chợ Hàn",
            "Quán Bún Bò Chợ Cồn",
            "Quán Ăn Ngon");
    }

    [Fact]
    public async Task Search_SupportsVietnameseCategoryAliasesCrossFieldAndLiteralSymbols()
    {
        await using var db = TestDbContext.Create();
        var food = PoiCategory.Create("Food & Drink", null);
        var attraction = PoiCategory.Create("Attraction", null);
        db.PoiCategories.AddRange(food, attraction);
        await db.SaveChangesAsync();

        db.PointsOfInterest.AddRange(
            PointOfInterest.Create(food, "Hải sản Bé Mặn", 16.060m, 108.240m, 1, Now, "Võ Nguyên Giáp, Mỹ Khê, Đà Nẵng"),
            PointOfInterest.Create(attraction, "100% Eco Park", 16.070m, 108.230m, 1, Now, "Đà Nẵng"),
            PointOfInterest.Create(attraction, "Special_Under_Score", 16.071m, 108.231m, 1, Now, "Đà Nẵng"),
            PointOfInterest.Create(attraction, "[VIP] Heritage Zone", 16.072m, 108.232m, 1, Now, "Đà Nẵng"));
        await db.SaveChangesAsync();

        var handler = new ExplorePoisQueryHandler(db, new FixedClock(Now), NullLogger<ExplorePoisQueryHandler>.Instance);

        var byCategoryAccented = await handler.Handle(new ExplorePoisQuery { Search = "ẩm thực" }, CancellationToken.None);
        byCategoryAccented.Value.Items.Should().ContainSingle(x => x.Name == "Hải sản Bé Mặn");

        var byCategoryAscii = await handler.Handle(new ExplorePoisQuery { Search = "am thuc" }, CancellationToken.None);
        byCategoryAscii.Value.Items.Should().ContainSingle(x => x.Name == "Hải sản Bé Mặn");

        var crossField = await handler.Handle(new ExplorePoisQuery { Search = "hải sản mỹ khê" }, CancellationToken.None);
        crossField.Value.Items.Should().ContainSingle(x => x.Name == "Hải sản Bé Mặn");

        var percent = await handler.Handle(new ExplorePoisQuery { Search = "%" }, CancellationToken.None);
        percent.Value.Items.Should().ContainSingle(x => x.Name == "100% Eco Park");

        var underscore = await handler.Handle(new ExplorePoisQuery { Search = "_" }, CancellationToken.None);
        underscore.Value.Items.Should().ContainSingle(x => x.Name == "Special_Under_Score");

        var bracket = await handler.Handle(new ExplorePoisQuery { Search = "[" }, CancellationToken.None);
        bracket.Value.Items.Should().ContainSingle(x => x.Name == "[VIP] Heritage Zone");
    }

    [Fact]
    public async Task WarmCache_ServesExploreOpenNowSearchCitiesCategoriesAndBehaviorWithoutDatabaseAccess()
    {
        await using var db = TestDbContext.Create();
        var shopping = PoiCategory.Create("Shopping", null);
        db.PoiCategories.Add(shopping);
        await db.SaveChangesAsync();

        var choHan = PointOfInterest.Create(shopping, "Chợ Hàn", 16.068m, 108.224m, 1, Now, "119 Trần Phú, Đà Nẵng");
        choHan.SetCity("Đà Nẵng");
        for (byte day = 0; day < 7; day++)
        {
            choHan.AddOpeningHour(PoiOpeningHour.Create(day, new TimeOnly(6, 0), new TimeOnly(20, 0), false));
        }

        db.PointsOfInterest.Add(choHan);
        await db.SaveChangesAsync();

        db.PoiPhotos.Add(PoiPhoto.Create(choHan, "https://example.com/chohan.jpg", "Chợ Hàn", 0));
        db.RecommendationBehaviorEvents.Add(RecommendationBehaviorEvent.Create(
            travelerUserId: 99,
            poiId: choHan.Id,
            itineraryId: null,
            eventType: RecommendationEventType.Like,
            originalPosition: null,
            newPosition: null,
            wasMandatory: null,
            source: RecommendationCaptureSource.PoiDetail,
            occurredAtUtc: Now,
            clientEventId: Guid.NewGuid()));
        await db.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var warmExplore = new ExplorePoisQueryHandler(db, new FixedClock(Now), NullLogger<ExplorePoisQueryHandler>.Instance, cache);
        var warmResult = await warmExplore.Handle(new ExplorePoisQuery(), CancellationToken.None);
        warmResult.IsSuccess.Should().BeTrue();
        warmResult.Value.Items.Should().ContainSingle(x => x.ThumbnailUrl == "https://example.com/chohan.jpg");

        var warmBehavior = new PersonalBehaviorFeatureAggregator(db, cache);
        var initialBehavior = await warmBehavior.AggregateAsync(99, [choHan.Id], [shopping.Id], CancellationToken.None);
        initialBehavior.PoiCounts[choHan.Id].LikeCount.Should().Be(1);
        initialBehavior.CategoryCounts[shopping.Id].DistinctInteractedPoiCount.Should().Be(1);

        var strictDb = new Mock<IApplicationDbContext>(MockBehavior.Strict);
        var cachedExplore = new ExplorePoisQueryHandler(strictDb.Object, new FixedClock(Now), NullLogger<ExplorePoisQueryHandler>.Instance, cache);
        var openSearchResult = await cachedExplore.Handle(
            new ExplorePoisQuery { Search = "chợ", OpenNow = true, City = "Đà Nẵng" },
            CancellationToken.None);
        openSearchResult.IsSuccess.Should().BeTrue();
        openSearchResult.Value.Items.Should().ContainSingle(x =>
            x.Name == "Chợ Hàn"
            && x.IsOpenNow
            && x.ThumbnailUrl == "https://example.com/chohan.jpg");

        var cachedCities = new GetPoiCitiesQueryHandler(strictDb.Object, cache);
        var citiesResult = await cachedCities.Handle(new GetPoiCitiesQuery(), CancellationToken.None);
        citiesResult.IsSuccess.Should().BeTrue();
        citiesResult.Value.Should().ContainSingle(c => c.City == "Đà Nẵng" && c.PoiCount == 1);

        var cachedCategories = new GetPoiCategoriesQueryHandler(strictDb.Object, cache);
        var categoriesResult = await cachedCategories.Handle(new GetPoiCategoriesQuery(), CancellationToken.None);
        categoriesResult.IsSuccess.Should().BeTrue();
        categoriesResult.Value.Should().ContainSingle(c => c.Name == "Shopping" && c.PoiCount == 1);

        var cachedBehavior = new PersonalBehaviorFeatureAggregator(strictDb.Object, cache);
        var cachedBehaviorResult = await cachedBehavior.AggregateAsync(99, [choHan.Id], [shopping.Id], CancellationToken.None);
        cachedBehaviorResult.PoiCounts[choHan.Id].LikeCount.Should().Be(1);
        cachedBehaviorResult.CategoryCounts[shopping.Id].LikeCount.Should().Be(1);

        strictDb.VerifyNoOtherCalls();

        PoiCatalogCache.Invalidate(cache);
        PoiCatalogCache.TryGetCachedActiveCatalog(cache, out _).Should().BeFalse();
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }
}