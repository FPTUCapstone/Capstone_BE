using FluentAssertions;

using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.Domain;

public sealed class PoiOpeningCalendarTests
{
    private static OpeningInterval[]? Intervals(
        OpeningDay? weekday,
        (TimeOnly Start, TimeOnly End)? lunchBreak,
        OpeningDay? special) =>
        PoiOpeningCalendar.IntervalsOn(weekday, lunchBreak, special)?.ToArray();

    private static readonly TimeOnly Seven30 = new(7, 30);
    private static readonly TimeOnly Eleven30 = new(11, 30);
    private static readonly TimeOnly Thirteen30 = new(13, 30);
    private static readonly TimeOnly Seventeen = new(17, 0);

    [Fact]
    public void WeekdayWithoutBreak_IsOneInterval() =>
        Intervals(OpeningDay.OpenBetween(Seven30, Seventeen), null, null)
            .Should().Equal(new OpeningInterval(Seven30, Seventeen));

    [Fact]
    public void Break_SplitsTheDay() =>
        Intervals(OpeningDay.OpenBetween(Seven30, Seventeen), (Eleven30, Thirteen30), null)
            .Should().Equal(new OpeningInterval(Seven30, Eleven30), new OpeningInterval(Thirteen30, Seventeen));

    [Fact]
    public void BreakOutsideTheHours_IsIgnored() =>
        Intervals(OpeningDay.OpenBetween(Seven30, Eleven30), (Eleven30, Thirteen30), null)
            .Should().Equal(new OpeningInterval(Seven30, Eleven30));

    [Fact]
    public void ClosedWeekday_IsEmpty() =>
        Intervals(OpeningDay.Closed, null, null).Should().BeEmpty();

    [Fact]
    public void MissingWeekday_IsUnknown() =>
        Intervals(null, null, null).Should().BeNull();

    [Fact]
    public void ClosedSpecialDay_WinsOverTheWeekday() =>
        Intervals(OpeningDay.OpenBetween(Seven30, Seventeen), (Eleven30, Thirteen30), OpeningDay.Closed)
            .Should().BeEmpty();

    [Fact]
    public void SpecialHours_ReplaceTheWeekdayAndItsBreak() =>
        Intervals(
                OpeningDay.OpenBetween(Seven30, Seventeen),
                (Eleven30, Thirteen30),
                OpeningDay.OpenBetween(new TimeOnly(9, 0), new TimeOnly(12, 0)))
            .Should().Equal(new OpeningInterval(new TimeOnly(9, 0), new TimeOnly(12, 0)));

    [Fact]
    public void SpecialDay_AppliesEvenWithoutWeekdayHours() =>
        Intervals(null, null, OpeningDay.OpenBetween(Seven30, Seventeen))
            .Should().Equal(new OpeningInterval(Seven30, Seventeen));
}