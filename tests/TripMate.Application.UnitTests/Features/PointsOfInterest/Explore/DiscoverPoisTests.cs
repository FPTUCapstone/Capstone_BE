using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Explore;

public sealed class DiscoverPoisTests
{
    [Fact]
    public async Task SameCityRanksByEachProfileWithoutLeakingAcrossTravelers()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var beach = PointOfInterest.Create(PoiCategory.Create("Bãi biển", null), "Biển", 16m, 108m, 1, now);
        var culture = PointOfInterest.Create(PoiCategory.Create("Văn hóa", null), "Di tích", 16.6m, 108m, 1, now);
        beach.SetCity("Đà Nẵng");
        culture.SetCity("Đà Nẵng");
        db.PointsOfInterest.AddRange(beach, culture);
        db.TravelerProfiles.AddRange(
            TravelerProfile.Create(11, "[\"culture\"]", now),
            TravelerProfile.Create(12, "[\"beach\"]", now));
        await db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var handler = CreateHandler(db, cache);
        var filters = new ExplorePoisQuery { City = "Đà Nẵng", OriginLatitude = 16m, OriginLongitude = 108m };
        foreach (var (user, expected) in new[] { (11, culture.Id), (12, beach.Id), (11, culture.Id) })
        {
            var page = (await handler.Handle(new(user, filters, "personalized", null), default)).Value;
            Assert.True(page.HasPreferences);
            Assert.Equal(1, page.PersonalizedCount);
            Assert.Equal(2, page.TotalCount);
            var ordered = page.Items.ToArray();
            Assert.Equal(expected, ordered[0].Id);
            Assert.NotNull(ordered[0].RecommendationReason);
            Assert.Null(ordered[1].RecommendationReason);
        }

        var unconfigured = (await handler.Handle(new(13, filters, "personalized", null), default)).Value;
        Assert.False(unconfigured.HasPreferences);
        Assert.Equal(0, unconfigured.PersonalizedCount);
        Assert.All(unconfigured.Items, item => Assert.Null(item.RecommendationReason));
    }

    [Fact]
    public void RejectsUnknownFeedAndStyle()
    {
        var validator = new DiscoverPoisQueryValidator();
        var filters = new ExplorePoisQuery();
        Assert.False(validator.Validate(new DiscoverPoisQuery(11, filters, "unknown", null)).IsValid);
        Assert.False(validator.Validate(new DiscoverPoisQuery(11, filters, "personalized", "unknown")).IsValid);
        Assert.True(validator.Validate(new DiscoverPoisQuery(11, filters, "personalized", "photo")).IsValid);
    }

    [Fact]
    public async Task PhotoAndScenicUseVietnameseTagsAndCategoriesWhenScoresAreMissing()
    {
        await using var db = CreateDb();
        var general = PoiCategory.Create("General", null);
        var nature = PoiCategory.Create("Điểm tham quan thiên nhiên", null);
        var tagged = PointOfInterest.Create(general, "Tagged", 16m, 108m, 1, DateTimeOffset.UtcNow);
        tagged.SetCity("Đà Nẵng");
        tagged.AddTag(Tag.Create("Chụp ảnh"));
        tagged.AddTag(Tag.Create("Ngắm cảnh"));
        var natural = PointOfInterest.Create(nature, "Natural", 16m, 108m, 1, DateTimeOffset.UtcNow);
        natural.SetCity("Đà Nẵng");
        var unrelated = PointOfInterest.Create(general, "Unrelated", 16m, 108m, 1, DateTimeOffset.UtcNow);
        unrelated.SetCity("Đà Nẵng");
        db.PointsOfInterest.AddRange(tagged, natural, unrelated);
        await db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var handler = CreateHandler(db, cache);
        var filters = new ExplorePoisQuery { City = "Đà Nẵng" };
        var photo = (await handler.Handle(new(11, filters, "personalized", "photo"), default)).Value;
        Assert.Equal("Có thẻ chụp ảnh", Assert.Single(photo.Items, p => p.RecommendationReason != null).RecommendationReason);
        var scenic = (await handler.Handle(new(11, filters, "personalized", "scenic"), default)).Value;
        Assert.Equal(2, scenic.PersonalizedCount);
        Assert.Equal("Có thẻ ngắm cảnh", scenic.Items.Single(p => p.Id == tagged.Id).RecommendationReason);
        Assert.Equal("Thuộc nhóm tham quan thiên nhiên", scenic.Items.Single(p => p.Id == natural.Id).RecommendationReason);
        Assert.Null(scenic.Items.Single(p => p.Id == unrelated.Id).RecommendationReason);
    }

    [Fact]
    public async Task StylePromotesWithoutPreferencesAndPagesDoNotRepeat()
    {
        await using var db = CreateDb();
        var culture = PoiCategory.Create("Culture", null);
        var food = PoiCategory.Create("Food", null);
        for (var i = 0; i < 23; i++)
        {
            var poi = PointOfInterest.Create(i < 21 ? culture : food, $"Place {i:D2}", 16m, 108m, 1, DateTimeOffset.UtcNow);
            poi.SetCity("Đà Nẵng");
            db.PointsOfInterest.Add(poi);
        }
        var other = PointOfInterest.Create(culture, "Other city", 16m, 108m, 1, DateTimeOffset.UtcNow);
        other.SetCity("Huế");
        db.PointsOfInterest.Add(other);
        await db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var handler = CreateHandler(db, cache);
        var filters = new ExplorePoisQuery { City = "Đà Nẵng", PageSize = 10 };
        var pages = new List<PagedPoiResponseDto>();
        for (var page = 1; page <= 3; page++)
        {
            var result = await handler.Handle(new DiscoverPoisQuery(11, filters with { Page = page },
                DiscoverPoisQuery.FeedPersonalized, "culture"), default);
            pages.Add(result.Value);
        }
        Assert.All(pages, p => Assert.Equal(21, p.PersonalizedCount));
        Assert.All(pages, p => Assert.False(p.HasPreferences));
        var items = pages.SelectMany(p => p.Items).ToArray();
        Assert.Equal(23, items.Select(p => p.Id).Distinct().Count());
        Assert.All(items.Take(21), p => Assert.NotNull(p.RecommendationReason));
        Assert.All(items.Skip(21), p => Assert.Null(p.RecommendationReason));
        Assert.All(items, p => Assert.Equal("Đà Nẵng", p.City));
    }

    [Fact]
    public async Task FavoritesAreScopedToTravelerAndCity()
    {
        await using var db = CreateDb();
        var category = PoiCategory.Create("Culture", null);
        var own = PointOfInterest.Create(category, "Own", 16m, 108m, 1, DateTimeOffset.UtcNow);
        var other = PointOfInterest.Create(category, "Other", 16m, 108m, 1, DateTimeOffset.UtcNow);
        own.SetCity("Đà Nẵng");
        other.SetCity("Đà Nẵng");
        db.PointsOfInterest.AddRange(own, other);
        await db.SaveChangesAsync();
        db.PoiFavorites.AddRange(PoiFavorite.Create(11, own.Id, DateTimeOffset.UtcNow),
            PoiFavorite.Create(12, other.Id, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var handler = CreateHandler(db, cache);
        var result = await handler.Handle(new DiscoverPoisQuery(11, new ExplorePoisQuery { City = "Đà Nẵng" },
            DiscoverPoisQuery.FeedFavorites, null), default);
        Assert.Equal(own.Id, Assert.Single(result.Value.Items).Id);
        var empty = await handler.Handle(new DiscoverPoisQuery(11, new ExplorePoisQuery { City = "Huế" },
            DiscoverPoisQuery.FeedFavorites, null), default);
        Assert.Empty(empty.Value.Items);
    }

    [Fact]
    public async Task SearchMatchesVietnameseWithoutDiacriticsAndHandlesDWithStroke()
    {
        await using var db = CreateDb();
        var beachCat = PoiCategory.Create("Bãi biển", null);
        var beach = PointOfInterest.Create(beachCat, "Bãi biển Mỹ Khê", 16.05m, 108.24m, 1, DateTimeOffset.UtcNow,
            address: "Đường Võ Nguyên Giáp, Đà Nẵng");
        beach.SetCity("Đà Nẵng");
        var temple = PointOfInterest.Create(PoiCategory.Create("Văn hóa", null), "Chùa Cầu", 15.88m, 108.32m, 1, DateTimeOffset.UtcNow);
        temple.SetCity("Hội An");
        db.PointsOfInterest.AddRange(beach, temple);
        await db.SaveChangesAsync();

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var handler = new ExplorePoisQueryHandler(db, new FakeDateTimeProvider { UtcNow = DateTimeOffset.UtcNow },
            NullLogger<ExplorePoisQueryHandler>.Instance, cache);

        var byName = (await handler.Handle(new ExplorePoisQuery { Search = "bien my khe" }, default)).Value;
        Assert.Equal(beach.Id, Assert.Single(byName.Items).Id);

        var byAddress = (await handler.Handle(new ExplorePoisQuery { Search = "da nang" }, default)).Value;
        Assert.Equal(beach.Id, Assert.Single(byAddress.Items).Id);
    }

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static DiscoverPoisQueryHandler CreateHandler(ApplicationDbContext db, IMemoryCache cache) =>
        new(db, new FakeDateTimeProvider { UtcNow = DateTimeOffset.UtcNow },
            NullLogger<ExplorePoisQueryHandler>.Instance, cache, new PersonalBehaviorFeatureAggregator(db),
            Options.Create(new PersonalizationRankingOptions()));
}