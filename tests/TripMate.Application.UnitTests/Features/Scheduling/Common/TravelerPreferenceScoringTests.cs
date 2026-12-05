using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Features.Scheduling.Common;

public class TravelerPreferenceScoringTests
{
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
    public void CalculatePreferenceScore_EnglishInterestMatchesVietnamesePoiTag(
        string interest, string tag)
    {
        var poi = CreatePoi("Unmatched", tag);
        var preferences = TravelerPreferenceScoring.ParsePreferenceTokens(
            System.Text.Json.JsonSerializer.Serialize(new[] { interest }));

        TravelerPreferenceScoring.CalculatePreferenceScore(poi, preferences).Should().Be(100);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-json")]
    [InlineData("[]")]
    public void ParsePreferenceTokens_NoUsableTokens_ReturnsEmpty(string? interestTagsJson)
    {
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens(interestTagsJson);

        tokens.Should().BeEmpty();
    }

    [Fact]
    public void ParsePreferenceTokens_TrimsNormalizesCaseAndFoldsDiacritics()
    {
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens("[\"  CULT\u00daRE  \"]");

        tokens.Should().Equal("culture");
        tokens.Comparer.Should().BeSameAs(StringComparer.Ordinal);
    }

    [Fact]
    public void CalculatePreferenceScore_MatchingCategory_AddsOneHundred()
    {
        var poi = CreatePoi("Culture");
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens("[\"culture\"]");

        var score = TravelerPreferenceScoring.CalculatePreferenceScore(poi, tokens);

        score.Should().Be(100);
    }

    [Fact]
    public void CalculatePreferenceScore_NonMatchingCategoryAndUnknownToken_AddZero()
    {
        var poi = CreatePoi("Nature");
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens("[\"unknown\"]");

        var score = TravelerPreferenceScoring.CalculatePreferenceScore(poi, tokens);

        score.Should().Be(0);
    }

    [Fact]
    public void CalculatePreferenceScore_EachMatchingTagAddsOneHundred()
    {
        var poi = CreatePoi("Nature", "Museum", "Heritage", "Beach");
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens("[\"museum\",\"heritage\"]");

        var score = TravelerPreferenceScoring.CalculatePreferenceScore(poi, tokens);

        score.Should().Be(200);
    }

    [Fact]
    public void CalculatePreferenceScore_CategoryAndMatchingTagsAccumulate()
    {
        var poi = CreatePoi("Culture", "Museum", "Heritage");
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens(
            "[\"culture\",\"museum\",\"heritage\",\"unknown\"]");

        var score = TravelerPreferenceScoring.CalculatePreferenceScore(poi, tokens);

        score.Should().Be(300);
    }

    [Fact]
    public void CalculatePreferenceScore_NoPreferenceTokens_ReturnsZero()
    {
        var poi = CreatePoi("Culture", "Museum");

        var score = TravelerPreferenceScoring.CalculatePreferenceScore(poi, new HashSet<string>());

        score.Should().Be(0);
    }

    [Fact]
    public void ParseAndScore_SamePoiAndInput_AreDeterministic()
    {
        var poi = CreatePoi("Culture", "Museum", "Heritage");

        var firstTokens = TravelerPreferenceScoring.ParsePreferenceTokens(
            "[\"culture\",\"museum\"]");
        var secondTokens = TravelerPreferenceScoring.ParsePreferenceTokens(
            "[\"culture\",\"museum\"]");
        var firstScore = TravelerPreferenceScoring.CalculatePreferenceScore(poi, firstTokens);
        var secondScore = TravelerPreferenceScoring.CalculatePreferenceScore(poi, secondTokens);

        secondTokens.Should().BeEquivalentTo(firstTokens);
        secondScore.Should().Be(firstScore).And.Be(200);
    }

    [Theory]
    [InlineData("Bãi biển", "Beach", "beach")]
    [InlineData("Văn hóa", "Culture", "culture")]
    [InlineData("Ẩm thực", "Food & Drink", "culinary")]
    [InlineData("Bảo tàng", "Museum", "museum")]
    [InlineData("Thiên nhiên", "Nature", "nature")]
    [InlineData("Điểm tham quan thiên nhiên", "Natural attraction", "natural attraction")]
    [InlineData("Công viên chủ đề", "Theme park", "theme park")]
    [InlineData("Công viên nước", "Water park", "water park")]
    public void CalculatePreferenceScore_TranslatedCategory_PreservesEnglishScore(string vietnamese, string english, string interest)
    {
        var preferences = new HashSet<string> { interest };
        TravelerPreferenceScoring.CalculatePreferenceScore(CreatePoi(vietnamese), preferences)
            .Should().Be(TravelerPreferenceScoring.CalculatePreferenceScore(CreatePoi(english), preferences)).And.Be(100);
    }

    [Fact]
    public void CalculatePreferenceScore_GeneralTagRepeatingCategory_DoesNotCountInterestTwice()
    {
        var poi = CreatePoi("Ẩm thực", "Ẩm thực", "Hải sản", "Nhậu", "Địa phương");
        TravelerPreferenceScoring.CalculatePreferenceScore(poi, new HashSet<string> { "culinary" })
            .Should().Be(100);
    }

    [Fact]
    public void CalculatePreferenceScore_TagAliases_CountEachMatchedInterestOnce()
    {
        var poi = CreatePoi("Nature", "Ẩm thực", "Culinary", "food & drink", "Chụp ảnh", "Photography");
        TravelerPreferenceScoring.CalculatePreferenceScore(poi, new HashSet<string> { "culinary", "photography" })
            .Should().Be(200);
    }

    [Fact]
    public void CalculatePreferenceScore_AdditionalUnmatchedDetails_DoNotIncreaseScore()
    {
        var preferences = new HashSet<string> { "culinary" };
        var general = CreatePoi("Nature", "Ẩm thực");
        var detailed = CreatePoi("Nature", "Ẩm thực", "Hải sản", "Nhậu", "Cơm", "Địa phương");
        TravelerPreferenceScoring.CalculatePreferenceScore(detailed, preferences)
            .Should().Be(TravelerPreferenceScoring.CalculatePreferenceScore(general, preferences)).And.Be(100);
    }

    [Theory]
    [InlineData("Địa phương", "dia phuong")]
    [InlineData("Hải sản", "hai san")]
    [InlineData("Đặc sản", "dac san")]
    [InlineData("Ẩm thực", "culinary")]
    public void ParsePreferenceTokens_DatabaseTagVocabularyMatchesPoiNormalization(string tag, string expected)
    {
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens(
            System.Text.Json.JsonSerializer.Serialize(new[] { tag }));
        tokens.Should().Equal(expected);
        TravelerPreferenceScoring.CalculatePreferenceScore(CreatePoi("Unmatched", tag), tokens).Should().Be(100);
    }

    private static PointOfInterest CreatePoi(string categoryName, params string[] tagNames)
    {
        var poi = PointOfInterest.Create(
            PoiCategory.Create(categoryName, null),
            "Test POI",
            16.0471m,
            108.2068m,
            1,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        foreach (var tagName in tagNames)
        {
            poi.AddTag(Tag.Create(tagName));
        }

        return poi;
    }

    [Fact]
    public void ParsePreferenceTokens_VietnameseNames_EqualEnglishKeys()
    {
        var vietnamese = TravelerPreferenceScoring.ParsePreferenceTokens("[\"Biển\",\"Thiên nhiên\",\"Chụp ảnh đẹp\"]");
        var english = TravelerPreferenceScoring.ParsePreferenceTokens("[\"beach\",\"nature\",\"photography\"]");

        vietnamese.Should().BeEquivalentTo(english);
    }

    [Fact]
    public void CalculatePreferenceScore_VietnameseCategoryAndTags_ScoreLikeEnglish()
    {
        var vietnamesePoi = CreatePoi("Bãi biển", "Thư giãn", "Chụp ảnh");
        var englishPoi = CreatePoi("Beach", "relaxation", "photography");

        var vietnameseTokens = TravelerPreferenceScoring.ParsePreferenceTokens("[\"Biển\",\"Thư giãn\"]");
        var englishTokens = TravelerPreferenceScoring.ParsePreferenceTokens("[\"beach\",\"relaxation\"]");

        TravelerPreferenceScoring.CalculatePreferenceScore(vietnamesePoi, vietnameseTokens)
            .Should().Be(TravelerPreferenceScoring.CalculatePreferenceScore(englishPoi, englishTokens))
            .And.Be(200);
    }
}