using FluentAssertions;

using TripMate.Application.Features.Itineraries.Common;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class ItineraryTitleTests
{
    // 2026-12-19 18:00 UTC is 2026-12-20 01:00 in Vietnam: the display date is the Vietnamese one.
    private static readonly DateTimeOffset StartAt = new(2026, 12, 19, 18, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Generated itinerary - 19 Dec 2026")]
    [InlineData("Generated itinerary")]
    [InlineData("generated itinerary - 19 dec 2026")]
    [InlineData("  Generated itinerary -   19 Dec 2026  ")]
    public void TheGeneratedBoilerplate_BecomesAVietnameseTitleWithTheStartDate(string stored)
    {
        ItineraryTitle.ForDisplay(stored, StartAt).Should().Be("Lịch trình 20/12/2026");
    }

    [Fact]
    public void TheBoilerplate_WithoutAStartDate_BecomesAGenericVietnameseTitle()
    {
        ItineraryTitle.ForDisplay("Generated itinerary - 19 Dec 2026", null).Should().Be("Lịch trình");
    }

    [Theory]
    [InlineData("Đà Nẵng cùng gia đình")]
    [InlineData("Generated itinerary for my parents")]
    [InlineData("My Generated itinerary - 19 Dec 2026")]
    public void ATitleTheTravelerChose_IsKeptAsItIs(string stored)
    {
        ItineraryTitle.ForDisplay(stored, StartAt).Should().Be(stored);
    }

    [Fact]
    public void ACustomTitle_IsTrimmed()
    {
        ItineraryTitle.ForDisplay("  Chuyến Hội An  ", StartAt).Should().Be("Chuyến Hội An");
    }

    [Fact]
    public void ALongCustomTitle_IsNotShortened()
    {
        var title = new string('a', 200);

        ItineraryTitle.ForDisplay(title, StartAt).Should().Be(title);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankTitle_ReturnsNull_SoTheCallerKeepsItsOwnFallback(string? stored)
    {
        ItineraryTitle.ForDisplay(stored, StartAt).Should().BeNull();
    }
}
