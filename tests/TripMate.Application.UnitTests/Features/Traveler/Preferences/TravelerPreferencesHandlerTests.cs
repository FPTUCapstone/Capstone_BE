using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Traveler.Preferences.Common;
using TripMate.Application.Features.Traveler.Preferences.Get;
using TripMate.Application.Features.Traveler.Preferences.GetOptions;
using TripMate.Application.Features.Traveler.Preferences.Update;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.Traveler.Preferences;

public sealed class TravelerPreferencesHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Interests_KeepEntertainmentDistinctFromAdventure()
    {
        await using var db = CreateDbContext();
        db.Tags.AddRange(Tag.Create("Giải trí"), Tag.Create("Phiêu lưu"));
        await db.SaveChangesAsync();

        var catalog = await InterestOptionCatalog.LoadAsync(db, default);
        catalog.Options.Select(option => option.Key).Should().BeEquivalentTo("adventure", "Giải trí");
        catalog.Canonicalize("Phiêu lưu").Should().Be("adventure");
        catalog.Canonicalize("giai tri").Should().Be("Giải trí");
        catalog.Canonicalize("Trong nhà").Should().Be("Giải trí");
    }

    /// <summary>Lodging-class and Michelin tags describe a POI, not a travel interest, so no chip is offered for them.</summary>
    [Fact]
    public async Task Interests_OmitLodgingClassAndMichelinTags()
    {
        await using var db = CreateDbContext();
        db.Tags.AddRange(
            Tag.Create("Ẩm thực"),
            Tag.Create("Biển"),
            Tag.Create("Khách sạn 2 sao"),
            Tag.Create("Khách sạn 3 sao"),
            Tag.Create("Khách sạn 4 sao"),
            Tag.Create("Khách sạn 5 sao"),
            Tag.Create("Căn hộ dịch vụ"),
            Tag.Create("Farmstay / Glamping"),
            Tag.Create("Homestay"),
            Tag.Create("Hostel"),
            Tag.Create("Villa"),
            Tag.Create("Michelin"));
        await db.SaveChangesAsync();

        var catalog = await InterestOptionCatalog.LoadAsync(db, default);

        catalog.Options.Select(option => option.Key).Should().Equal("beach", "culinary");
        catalog.Canonicalize("Michelin").Should().Be("culinary");
        catalog.Canonicalize("Khách sạn 5 sao").Should().BeNull();
    }

    [Fact]
    public async Task GetOptions_ReturnsOnlyGeneralDatabaseTagsWithStableLegacyKeysAndVietnameseLabels()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        db.PoiCategories.AddRange(
            PoiCategory.Create("Museum", null),
            PoiCategory.Create("Beach", null),
            PoiCategory.Create("Hotel", null),
            PoiCategory.Create("Restaurant", null),
            PoiCategory.Create("Vehicle Rental", null));
        db.Tags.AddRange(
            Tag.Create("Ẩm thực"),
            Tag.Create("Biển"),
            Tag.Create("Nghệ thuật"),
            Tag.Create("Tâm linh"),
            Tag.Create("Mì Quảng"),
            Tag.Create("Nem lụi"),
            Tag.Create("Hải sản"),
            Tag.Create("Cơm"),
            Tag.Create("Ăn vặt"),
            Tag.Create("Nhậu"),
            Tag.Create("Địa phương"));
        await db.SaveChangesAsync();

        var result = await new GetTravelerPreferenceOptionsQueryHandler(db)
            .Handle(new GetTravelerPreferenceOptionsQuery(travelerId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Interests.Select(option => option.Key).Should().Equal(
            "beach", "culinary", "Nghệ thuật", "Tâm linh");
        result.Value.Interests.Should().OnlyContain(option => option.Source == "Tag");
        result.Value.Interests.Single(option => option.Key == "beach").Label.Should().Be("Biển");
        result.Value.Interests.Single(option => option.Key == "culinary").Label.Should().Be("Ẩm thực");
        result.Value.PreferredTransportModes.Should().Equal("Walking", "Motorbike", "Car", "PublicTransit");
        result.Value.TravelPaces.Should().Equal("Relaxed", "Moderate", "Fast");
        result.Value.RiskTolerances.Should().Equal("Low", "Medium", "High");
        result.Value.FoodPreferences.Should().Equal(TravelerPreferenceKeys.FoodPreferences);
    }

    [Fact]
    public async Task GetOptions_WithNoTags_ReturnsNoSelectableInterests()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);

        var result = await new GetTravelerPreferenceOptionsQueryHandler(db)
            .Handle(new GetTravelerPreferenceOptionsQuery(travelerId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Interests.Should().BeEmpty();
    }

    [Fact]
    public async Task Get_WithoutProfileRow_ReturnsUnspecifiedRepresentation()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);

        var result = await new GetTravelerPreferencesQueryHandler(db)
            .Handle(new GetTravelerPreferencesQuery(travelerId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEquivalentTo(new TravelerPreferencesDto([], null, null, null, [], null));
    }

    [Fact]
    public async Task Get_OmitsStoredInterestsThatAreNoLongerOffered()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        db.PoiCategories.Add(PoiCategory.Create("Beach", null));
        db.TravelerProfiles.Add(TravelerProfile.Create(travelerId, "[\"beach\",\"Removed tag\"]", Now));
        await db.SaveChangesAsync();

        var result = await new GetTravelerPreferencesQueryHandler(db)
            .Handle(new GetTravelerPreferencesQuery(travelerId), CancellationToken.None);

        result.Value.Interests.Should().Equal("beach");
        result.Value.UpdatedAtUtc.Should().Be(Now);
    }

    [Theory]
    [InlineData(UserRole.TourOperator, AccountStatus.Active)]
    [InlineData(UserRole.Administrator, AccountStatus.Active)]
    [InlineData(UserRole.Traveler, AccountStatus.Locked)]
    [InlineData(UserRole.Traveler, AccountStatus.PendingEmailVerification)]
    public async Task AllHandlers_RejectUsersThatAreNotActiveTravelers(UserRole role, AccountStatus status)
    {
        await using var db = CreateDbContext();
        var userId = await SeedUserAsync(db, role, status);

        var options = await new GetTravelerPreferenceOptionsQueryHandler(db)
            .Handle(new GetTravelerPreferenceOptionsQuery(userId), CancellationToken.None);
        var get = await new GetTravelerPreferencesQueryHandler(db)
            .Handle(new GetTravelerPreferencesQuery(userId), CancellationToken.None);
        var update = await CreateUpdateHandler(db).Handle(Update(userId), CancellationToken.None);

        options.ErrorCode.Should().Be(TravelerPreferenceErrors.Forbidden);
        get.ErrorCode.Should().Be(TravelerPreferenceErrors.Forbidden);
        update.ErrorCode.Should().Be(TravelerPreferenceErrors.Forbidden);
        (await db.TravelerProfiles.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Update_WithoutRow_InsertsCanonicalValues()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        db.PoiCategories.Add(PoiCategory.Create("Beach", null));
        db.Tags.AddRange(Tag.Create("Biển"), Tag.Create("Ẩm thực"));
        await db.SaveChangesAsync();

        var result = await CreateUpdateHandler(db).Handle(
            Update(
                travelerId,
                interests: ["beach", "CULINARY", "Beach"],
                transport: "motorbike",
                pace: "moderate",
                risk: "medium",
                food: ["vegan", "Halal"]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEquivalentTo(new TravelerPreferencesDto(
            ["beach", "culinary"],
            "Motorbike",
            "Moderate",
            "Medium",
            ["Vegan", "Halal"],
            Now));
        var stored = await db.TravelerProfiles.AsNoTracking().SingleAsync();
        stored.InterestTagsJson.Should().Be("[\"beach\",\"culinary\"]");
        stored.FoodPreferencesJson.Should().Be("[\"Vegan\",\"Halal\"]");
        stored.PreferredTransportMode.Should().Be(TransportMode.Motorbike);
        stored.UpdatedAtUtc.Should().Be(Now);
    }

    [Fact]
    public async Task Update_WithExistingRow_ReplacesEveryDimension()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        db.PoiCategories.Add(PoiCategory.Create("Museum", null));
        var existing = TravelerProfile.CreateEmpty(travelerId, Now.AddDays(-1));
        existing.ReplacePreferences(
            "[\"Museum\"]",
            TransportMode.Car,
            TravelerPace.Fast,
            RiskToleranceLevel.High,
            "[\"Halal\"]",
            Now.AddDays(-1));
        db.TravelerProfiles.Add(existing);
        await db.SaveChangesAsync();

        var result = await CreateUpdateHandler(db).Handle(
            Update(travelerId, transport: "Walking"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var stored = await db.TravelerProfiles.AsNoTracking().SingleAsync();
        stored.InterestTagsJson.Should().BeNull();
        stored.PreferredTransportMode.Should().Be(TransportMode.Walking);
        stored.TravelPace.Should().BeNull();
        stored.RiskTolerance.Should().BeNull();
        stored.FoodPreferencesJson.Should().BeNull();
        stored.UpdatedAtUtc.Should().Be(Now);
    }

    [Fact]
    public async Task Update_WithEverythingEmpty_StoresUnspecifiedValues()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);

        var result = await CreateUpdateHandler(db).Handle(
            Update(travelerId, interests: [], food: []),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Interests.Should().BeEmpty();
        result.Value.FoodPreferences.Should().BeEmpty();
        var stored = await db.TravelerProfiles.AsNoTracking().SingleAsync();
        stored.InterestTagsJson.Should().BeNull();
        stored.FoodPreferencesJson.Should().BeNull();
    }

    [Fact]
    public async Task Update_WithUnknownInterest_FailsWithoutWriting()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        db.Tags.Add(Tag.Create("Biển"));
        await db.SaveChangesAsync();

        var result = await CreateUpdateHandler(db).Handle(
            Update(travelerId, interests: ["Beach", "Skydiving"], transport: "Car"),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(TravelerPreferenceErrors.InvalidOption);
        result.ErrorMetadata[TravelerPreferenceErrors.FieldMetadataKey]
            .Should().Be(TravelerPreferenceErrors.InterestsField);
        result.ErrorMetadata[TravelerPreferenceErrors.InvalidValuesMetadataKey]
            .Should().BeEquivalentTo(new[] { "Skydiving" });
        (await db.TravelerProfiles.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Update_WithCommercialCategoryAsInterest_FailsWithInvalidOption()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        db.PoiCategories.Add(PoiCategory.Create("Hotel", null));
        await db.SaveChangesAsync();

        var result = await CreateUpdateHandler(db).Handle(
            Update(travelerId, interests: ["Hotel"]),
            CancellationToken.None);

        result.ErrorCode.Should().Be(TravelerPreferenceErrors.InvalidOption);
    }

    [Fact]
    public async Task Update_DoesNotTouchUserColumns()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        var before = await db.Users.AsNoTracking().SingleAsync(user => user.Id == travelerId);

        await CreateUpdateHandler(db).Handle(Update(travelerId), CancellationToken.None);

        var after = await db.Users.AsNoTracking().SingleAsync(user => user.Id == travelerId);
        after.Should().BeEquivalentTo(before, options => options.Excluding(user => user.RefreshTokens));
    }

    [Fact]
    public async Task Update_SavedInterestIsMatchedBySchedulingPreferenceScoring()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        var category = PoiCategory.Create("nature", null);
        db.PoiCategories.Add(category);
        db.Tags.Add(Tag.Create("Thiên nhiên"));
        await db.SaveChangesAsync();

        (await CreateUpdateHandler(db).Handle(
            Update(travelerId, interests: ["NATURE"]),
            CancellationToken.None)).IsSuccess.Should().BeTrue();

        var json = await db.TravelerProfiles.AsNoTracking()
            .Select(profile => profile.InterestTagsJson)
            .SingleAsync();
        var poi = PointOfInterest.Create(category, "Scoring POI", 16.05m, 108.24m, travelerId, Now);
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens(json);

        TravelerPreferenceScoring.CalculatePreferenceScore(poi, tokens).Should().Be(100);
    }

    [Fact]
    public async Task Update_GranularSubTagsRollUpToGeneralParentAndGeneralTagsRoundTrip()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        db.Tags.AddRange(
            Tag.Create("Ẩm thực"),
            Tag.Create("Mì Quảng"),
            Tag.Create("Nem lụi"),
            Tag.Create("Hải sản"),
            Tag.Create("Nghệ thuật"),
            Tag.Create("Tâm linh"));
        await db.SaveChangesAsync();

        var result = await CreateUpdateHandler(db).Handle(
            Update(travelerId, interests: ["Ẩm thực", "CULINARY", "Mì Quảng", "Nem lụi", "hai san", "nghệ thuật", "nghe thuat"]),
            CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        result.Value.Interests.Should().Equal("culinary", "Nghệ thuật");
        var read = await new GetTravelerPreferencesQueryHandler(db)
            .Handle(new GetTravelerPreferencesQuery(travelerId), CancellationToken.None);
        read.Value.Interests.Should().Equal(result.Value.Interests);
        var stored = await db.TravelerProfiles.AsNoTracking().SingleAsync();
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens(stored.InterestTagsJson);
        var poi = PointOfInterest.Create(PoiCategory.Create("Ẩm thực", null), "Local culinary", 16m, 108m, travelerId, Now);
        poi.AddTag(Tag.Create("Nghệ thuật"));
        TravelerPreferenceScoring.CalculatePreferenceScore(poi, tokens).Should().Be(200);
    }

    [Fact]
    public async Task Get_RollsUpPreviouslyStoredGranularSubTagsToGeneralParentKeys()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        db.Tags.AddRange(Tag.Create("Ẩm thực"), Tag.Create("Thiên nhiên"), Tag.Create("Mì Quảng"), Tag.Create("Ngắm hoàng hôn"));
        db.TravelerProfiles.Add(TravelerProfile.Create(travelerId, "[\"Mì Quảng\",\"Nem lụi\",\"Ngắm hoàng hôn\"]", Now));
        await db.SaveChangesAsync();

        var result = await new GetTravelerPreferencesQueryHandler(db)
            .Handle(new GetTravelerPreferencesQuery(travelerId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Interests.Should().Equal("culinary", "nature");
    }

    [Fact]
    public async Task Get_PreservesLegacyKeysWhenTagsAreMissingWithoutRewritingStorage()
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        var json = System.Text.Json.JsonSerializer.Serialize(TravelerPreferenceKeys.InterestKeys);
        db.TravelerProfiles.Add(TravelerProfile.Create(travelerId, json, Now));
        await db.SaveChangesAsync();
        var result = await new GetTravelerPreferencesQueryHandler(db)
            .Handle(new GetTravelerPreferencesQuery(travelerId), CancellationToken.None);
        result.Value.Interests.Should().Equal(TravelerPreferenceKeys.InterestKeys);
        (await db.TravelerProfiles.AsNoTracking().SingleAsync()).InterestTagsJson.Should().Be(json);
        var update = await CreateUpdateHandler(db).Handle(Update(travelerId, interests: ["museum"]), CancellationToken.None);
        update.ErrorCode.Should().Be(TravelerPreferenceErrors.InvalidOption);
        (await db.TravelerProfiles.AsNoTracking().SingleAsync()).InterestTagsJson.Should().Be(json);
    }

    [Theory]
    [InlineData("adventure", "Phiêu lưu")]
    [InlineData("architecture", "Kiến trúc")]
    [InlineData("beach", "Biển")]
    [InlineData("culinary", "Ẩm thực")]
    [InlineData("culture", "Văn hóa")]
    [InlineData("heritage", "Di sản")]
    [InlineData("history", "Lịch sử")]
    [InlineData("museum", "Bảo tàng")]
    [InlineData("nature", "Thiên nhiên")]
    [InlineData("photography", "Chụp ảnh")]
    [InlineData("relaxation", "Thư giãn")]
    [InlineData("shopping", "Mua sắm")]
    public async Task LegacyEnglishKeys_RemainStableForVietnameseDictionaryTags(string key, string name)
    {
        await using var db = CreateDbContext();
        var travelerId = await SeedTravelerAsync(db);
        db.Tags.Add(Tag.Create(name));
        await db.SaveChangesAsync();
        var options = await new GetTravelerPreferenceOptionsQueryHandler(db)
            .Handle(new GetTravelerPreferenceOptionsQuery(travelerId), CancellationToken.None);
        options.Value.Interests.Should().Equal(new InterestOptionDto(key, "Tag", name));
        var update = await CreateUpdateHandler(db).Handle(
            Update(travelerId, interests: [key, name]), CancellationToken.None);
        update.IsSuccess.Should().BeTrue();
        update.Value.Interests.Should().Equal(key);
        var read = await new GetTravelerPreferencesQueryHandler(db)
            .Handle(new GetTravelerPreferencesQuery(travelerId), CancellationToken.None);
        read.Value.Interests.Should().Equal(key);
    }

    private static UpdateTravelerPreferencesCommandHandler CreateUpdateHandler(ApplicationDbContext db) =>
        new(db, new FakeDateTimeProvider { UtcNow = Now });

    private static UpdateTravelerPreferencesCommand Update(
        long userId,
        string?[]? interests = null,
        string? transport = null,
        string? pace = null,
        string? risk = null,
        string?[]? food = null) =>
        new(userId, interests, transport, pace, risk, food);

    private static Task<long> SeedTravelerAsync(ApplicationDbContext db) =>
        SeedUserAsync(db, UserRole.Traveler, AccountStatus.Active);

    private static async Task<long> SeedUserAsync(
        ApplicationDbContext db,
        UserRole role,
        AccountStatus status)
    {
        var user = new User
        {
            Email = $"preferences-{Guid.NewGuid():N}@example.test",
            FullName = "Preference User",
            Role = role,
            Status = status,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private static ApplicationDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }
}