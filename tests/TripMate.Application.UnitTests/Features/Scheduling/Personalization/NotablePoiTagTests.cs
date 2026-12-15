using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;

namespace TripMate.Application.UnitTests.Features.Scheduling.Personalization;

public sealed class NotablePoiTagTests
{
    [Theory]
    [InlineData("Nổi bật")]
    [InlineData("nổi bật")]
    [InlineData("NOI BAT")]
    [InlineData("  Nổi bật  ")]
    public void IsNotable_RecognizesTheTagWhateverTheDiacriticsAndCase(string tag) =>
        NotablePoiTag.IsNotable([tag]).Should().BeTrue();

    [Fact]
    public void IsNotable_IsFalseForOtherTagsAndForNoTags()
    {
        NotablePoiTag.IsNotable(["Lịch sử", "Biển"]).Should().BeFalse();
        NotablePoiTag.IsNotable([]).Should().BeFalse();
        NotablePoiTag.IsNotable(null).Should().BeFalse();
    }

    [Fact]
    public void Token_IsTheNormalizedFormOfTheTag() =>
        NotablePoiTag.Token.Should().Be("noi bat");
}