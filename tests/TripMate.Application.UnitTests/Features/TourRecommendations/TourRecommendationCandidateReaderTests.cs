using FluentAssertions;

using TripMate.Application.Features.TourRecommendations.Common;
using TripMate.Application.Features.TourRecommendations.Refresh;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.TourRecommendations;

public sealed class TourRecommendationCandidateReaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ReadBatchesAsync_Tour182MatchesItsThemesWithoutInferringRelaxationFromAttributes()
    {
        await using var db = TestDbContext.Create();
        const long operatorId = 8;
        await TourAuthoringTestData.SeedReferenceDataAsync(db);
        await PublicTourTestData.SeedOperatorAsync(db, operatorId);

        string[] poiCategoryNames = ["Bãi biển", "Danh lam & Di sản", "Natural attraction", "Thiên nhiên"];
        string[] poiTagNames =
        [
            "Biển", "Chụp ảnh đẹp", "Đêm", "Gia đình", "Lịch sử", "Miễn phí",
            "Ngắm hoàng hôn", "Phiêu lưu", "Tâm linh", "Văn hóa",
        ];
        var pois = poiCategoryNames.Select(name => PointOfInterest.Create(
            PoiCategory.Create(name, description: null), name, 16m, 108m, operatorId, Now)).ToArray();
        foreach (var name in poiTagNames)
        {
            pois[0].AddTag(Tag.Create(name));
        }

        var tourCategory = TourCategory.Create("CULTURE_HERITAGE", "Culture & Heritage");
        db.PointsOfInterest.AddRange(pois);
        db.TourCategories.Add(tourCategory);
        await db.SaveChangesAsync();

        var tour = Tour.CreateDraft(
            operatorId, tourCategory.Id, "Miền Trung di sản 4 ngày 3 đêm",
            "Central Vietnam heritage tour", 2_000_000m, 4,
            [TourAuthoringTestData.DestinationId], "Da Nang", TourAuthoringTestData.NewPolicy(),
            pois.Select((poi, index) => TourItineraryItem.Create(
                index + 1, 1, poi.Id, new TimeOnly(9, 0), 60, null)),
            [TourSchedule.Create(Now.AddDays(10), Now.AddDays(14), "Hotel lobby", 10, Now)],
            Now);
        tour.SubmitForReview(Now);
        tour.Approve(2, Now);
        tour.Publish(2, Now);
        db.Tours.Add(tour);
        await db.SaveChangesAsync();

        var reader = new TourRecommendationCandidateReader(db);
        var candidates = new List<TourRecommendationCandidate>();
        await foreach (var batch in reader.ReadBatchesAsync(Now, null, null, CancellationToken.None))
        {
            candidates.AddRange(batch);
        }

        string[] travelerInterests =
        [
            "adventure", "beach", "culture", "heritage", "history", "nature", "photography", "nightlife",
        ];
        var candidate = candidates.Should().ContainSingle().Which;
        candidate.InterestTokens.Should().Contain(travelerInterests);
        candidate.InterestTokens.Should().Contain(["ngam hoang hon", "tam linh"]);
        candidate.InterestTokens.Should().NotContain("relaxation");
        TourRecommendationScoring.Calculate(new TourRecommendationScoreInput(
            travelerInterests, candidate.InterestTokens, null, candidate.Destinations,
            false, false, null, null, candidate.BasePrice, [], [])).Score.Should().Be(100m);
        TourRecommendationScoring.Calculate(new TourRecommendationScoreInput(
            ["culture", "ngam hoang hon", "photography"], candidate.InterestTokens, null, candidate.Destinations,
            false, false, null, null, candidate.BasePrice, [], [])).Score.Should().Be(100m);
    }

    [Fact]
    public void SelectRepresentativeSchedule_PrefersEarliestMatchingBookableSchedule()
    {
        var schedules = new[]
        {
            NewSchedule(1, new DateTimeOffset(2026, 11, 10, 1, 0, 0, TimeSpan.Zero)),
            NewSchedule(3, new DateTimeOffset(2026, 12, 3, 1, 0, 0, TimeSpan.Zero)),
            NewSchedule(2, new DateTimeOffset(2026, 12, 3, 1, 0, 0, TimeSpan.Zero)),
        };

        var result = TourRecommendationCandidateReader.SelectRepresentativeSchedule(
            schedules,
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 5));

        result!.Id.Should().Be(2);
        result.MatchesRequestedDate.Should().BeTrue();
    }

    [Fact]
    public void SelectRepresentativeSchedule_DateMismatchFallsBackWithoutFilteringTour()
    {
        var result = TourRecommendationCandidateReader.SelectRepresentativeSchedule(
            [NewSchedule(1, new DateTimeOffset(2026, 11, 10, 1, 0, 0, TimeSpan.Zero))],
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 5));

        result!.Id.Should().Be(1);
        result.MatchesRequestedDate.Should().BeFalse();
    }

    [Fact]
    public void IsBookable_RejectsPastClosedInvalidAndSoldOutSchedules()
    {
        TourRecommendationCandidateReader.IsBookable(NewSchedule(1, Now.AddDays(-1)), Now)
            .Should().BeFalse();
        TourRecommendationCandidateReader.IsBookable(NewSchedule(2, Now.AddDays(1), reserved: 10), Now)
            .Should().BeFalse();
        TourRecommendationCandidateReader.IsBookable(NewSchedule(3, Now.AddDays(1), total: 0), Now)
            .Should().BeFalse();
        TourRecommendationCandidateReader.IsBookable(NewSchedule(4, Now.AddDays(1), deadline: Now), Now)
            .Should().BeFalse();
    }

    [Fact]
    public void ResolveCanonicalInterestKey_MapsFreeTextCategoryToCanonicalInterestKey()
    {
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey("Food & Drink")
            .Should().Be("culinary");
    }

    [Fact]
    public void ResolveCanonicalInterestKey_MapsVietnameseAdminTagToCanonicalInterestKey()
    {
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey("Ngắm bình minh")
            .Should().Be("nature");
    }

    [Theory]
    [InlineData("Culture", "culture")]
    [InlineData(" Architecture ", "architecture")]
    public void ResolveCanonicalInterestKey_RecognizesDirectKeysWithoutSynonyms(
        string rawToken, string canonicalKey)
    {
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey(rawToken)
            .Should().Be(canonicalKey);
    }

    [Fact]
    public void ResolveCanonicalInterestKey_ExcludesFreeTextWithoutACanonicalMatch()
    {
        // An arbitrary label must not be treated as evidence for an unrelated broader theme.
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey("Chụp ảnh hoàng hôn")
            .Should().BeNull();
    }

    [Theory]
    [InlineData("Văn hóa", "culture")]
    [InlineData("Bãi biển", "beach")]
    [InlineData("Biển", "beach")]
    [InlineData("Danh lam & Di sản", "heritage")]
    [InlineData("Giải trí", "giai tri")]
    [InlineData("Thiên nhiên", "nature")]
    [InlineData("Ẩm thực", "culinary")]
    [InlineData("Ngắm hoàng hôn", "nature")]
    [InlineData("Phiêu lưu", "adventure")]
    [InlineData("Chụp ảnh đẹp", "photography")]
    [InlineData("Đêm", "nightlife")]
    [InlineData("Lịch sử", "history")]
    [InlineData("Tâm linh", "tam linh")]
    [InlineData("Mua sắm", "shopping")]
    public void ResolveCanonicalInterestKey_MapsProductionVietnameseCategoryToCanonicalInterestKey(
        string rawToken, string canonicalKey)
    {
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey(rawToken)
            .Should().Be(canonicalKey);
    }

    [Theory]
    [InlineData("Bánh mì", "culinary")]
    [InlineData("Bánh xèo", "culinary")]
    [InlineData("Bún bò", "culinary")]
    [InlineData("Cao lầu", "culinary")]
    [InlineData("Chè", "culinary")]
    [InlineData("Cơm hến", "culinary")]
    [InlineData("Hải sản", "culinary")]
    [InlineData("Mì Quảng", "culinary")]
    [InlineData("Nem lụi", "culinary")]
    [InlineData("Food", "culinary")]
    [InlineData("Food Drink", "culinary")]
    [InlineData("Bảo tàng", "museum")]
    [InlineData("Di sản", "heritage")]
    [InlineData("Thắng cảnh", "heritage")]
    [InlineData("UNESCO", "heritage")]
    [InlineData("Spiritual", "tam linh")]
    [InlineData("Entertainment", "giai tri")]
    [InlineData("Vui chơi", "giai tri")]
    [InlineData("Nightlife", "nightlife")]
    [InlineData("Về đêm", "nightlife")]
    public void ResolveCanonicalInterestKey_MapsProductionTagToCanonicalInterestKey(
        string rawToken, string canonicalKey)
    {
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey(rawToken)
            .Should().Be(canonicalKey);
    }

    [Theory]
    [InlineData("chup anh dep", "photography")]
    [InlineData("dem", "nightlife")]
    [InlineData("ve dem", "nightlife")]
    public void ResolveCanonicalInterestKey_FoldsUndiacritizedDBeforeMatching(
        string rawToken, string canonicalKey)
    {
        // TM-71 finding P2-TM71-1: 'đ' is its own Unicode code point, not a combining mark, so a
        // fully undiacritized user input (no 'đ' at all, e.g. "gia dinh") must still match the
        // same canonical key a diacritic-ed "gia đình" already does.
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey(rawToken)
            .Should().Be(canonicalKey);
    }

    [Theory]
    [InlineData("Check in")]
    [InlineData("Must visit")]
    [InlineData("Nổi tiếng")]
    [InlineData("Sightseeing")]
    [InlineData("Lưu trú")]
    [InlineData("Gia đình")]
    [InlineData("Miễn phí")]
    [InlineData("Family")]
    [InlineData("gia dinh")]
    [InlineData("Cặp đôi")]
    public void ResolveCanonicalInterestKey_ExcludesGenericOrUnmappedProductionTags(
        string rawToken)
    {
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey(rawToken)
            .Should().BeNull();
    }

    [Theory]
    [InlineData("Chụp ảnh", "photography")]
    [InlineData("Kiến trúc", "architecture")]
    [InlineData("Thư giãn", "relaxation")]
    [InlineData("Cà phê", "culinary")]
    [InlineData("Bún", "culinary")]
    [InlineData("Cơm", "culinary")]
    [InlineData("Phở", "culinary")]
    [InlineData("Trà sữa", "culinary")]
    [InlineData("Đường phố", "culinary")]
    [InlineData("Hoạt động dưới nước", "adventure")]
    [InlineData("Ngắm cảnh", "ngam canh")]
    [InlineData("Nghệ thuật", "nghe thuat")]
    public void ResolveCanonicalInterestKey_MapsUnifiedVietnameseTagsToCanonicalKeys(
        string rawToken, string canonicalKey)
    {
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey(rawToken)
            .Should().Be(canonicalKey);
    }

    [Fact]
    public void ExtractCandidateInterestTokens_IncludesUnifiedPoiTagsCanonicalKeysAndTourCategories()
    {
        var tokens = TourRecommendationCandidateReader.ExtractCandidateInterestTokens(
            poiCategories: ["Thiên nhiên", "Lưu trú"],
            poiTags: ["Văn hóa", "Chụp ảnh", "Ngắm hoàng hôn", "Hải sản", "Địa phương"],
            tourCategory: "Culture & Heritage");

        tokens.Should().Contain(["nature", "culture", "heritage", "photography", "ngam hoang hon", "hai san", "culinary"]);
        tokens.Should().NotContain("dia phuong");
        tokens.Should().NotContain("luu tru");
    }

    [Theory]
    [InlineData("Dã ngoại", "nature", "adventure")]
    [InlineData("Trong nhà", "giai tri", "adventure")]
    [InlineData("Michelin", "culinary", "relaxation")]
    [InlineData("Về đêm", "nightlife", "nature")]
    [InlineData("Giải trí", "giai tri", "adventure")]
    public void ExtractCandidateInterestTokens_UsesTheSavedPreferenceTheme(
        string tag, string expected, string unrelated)
    {
        var tokens = TourRecommendationCandidateReader.ExtractCandidateInterestTokens([], [tag], null);
        tokens.Should().Contain(expected).And.NotContain(unrelated);
    }

    [Fact]
    public void ExtractCandidateInterestTokens_AttributesDoNotImplyExperienceThemes()
    {
        var tokens = TourRecommendationCandidateReader.ExtractCandidateInterestTokens(
            [], ["Miễn phí", "Gia đình", "Cặp đôi", "Nhóm bạn", "Du lịch một mình"], null);
        tokens.Should().NotContain("adventure").And.NotContain("relaxation");
    }

    [Fact]
    public void ResolveCanonicalInterestKey_BlankInputYieldsNoKey()
    {
        TourRecommendationCandidateReader.ResolveCanonicalInterestKey("  ")
            .Should().BeNull();
    }

    [Fact]
    public void ParseJsonArray_ParsesOperatorEnteredJsonStringArray()
    {
        TourRecommendationCandidateReader.ParseJsonArray("""["Motorbike","Car"]""")
            .Should().Equal("Motorbike", "Car");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{}")]
    public void ParseJsonArray_NullBlankOrMalformedJsonYieldsNoTokens(string? json)
    {
        TourRecommendationCandidateReader.ParseJsonArray(json).Should().BeEmpty();
    }

    [Fact]
    public void ParseJsonArray_SkipsBlankEntriesInTheArray()
    {
        TourRecommendationCandidateReader.ParseJsonArray("""["Vegetarian"," ","Halal",null]""")
            .Should().Equal("Vegetarian", "Halal");
    }

    private static TourRecommendationCandidateSchedule NewSchedule(
        long id,
        DateTimeOffset start,
        int total = 10,
        int reserved = 0,
        DateTimeOffset? deadline = null) =>
        new(id, start, start.AddDays(1), total, reserved, deadline);
}
