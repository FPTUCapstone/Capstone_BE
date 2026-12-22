using FluentAssertions;

using TripMate.Application.Features.Itineraries.PreTripCheck;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Domain;

/// <summary>UC-52 batch D (B1, B6, B7): breaks in the master data, and every "is it open" answer around them.</summary>
public sealed class PoiOpeningBreaksTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 3, 0, 0, TimeSpan.Zero);

    // Thursday 10/12/2026 in Vietnam (UTC+7).
    private static readonly DateOnly Thursday = new(2026, 12, 10);
    private const byte ThursdayDow = (byte)DayOfWeek.Thursday;

    private static readonly PoiOpeningHourValue OpenThursday =
        new(ThursdayDow, new TimeOnly(7, 30), new TimeOnly(17, 0), false);

    [Fact]
    public void Normalize_KeepsABreakInsideTheHours_OrderedByDay()
    {
        var data = Data([new PoiOpeningBreakValue(ThursdayDow, new TimeOnly(11, 30), new TimeOnly(13, 30))]);

        data.OpeningBreaks.Should().Equal(new PoiOpeningBreakValue(ThursdayDow, new TimeOnly(11, 30), new TimeOnly(13, 30)));
    }

    [Theory]
    [InlineData(7, 30, 9, 0)]   // starts at opening
    [InlineData(16, 0, 17, 0)]  // ends at closing
    [InlineData(12, 0, 11, 0)]  // ends before it starts
    public void Normalize_RejectsABreakNotStrictlyInsideTheHours(int fromHour, int fromMinute, int toHour, int toMinute)
    {
        var build = () => Data([new PoiOpeningBreakValue(
            ThursdayDow, new TimeOnly(fromHour, fromMinute), new TimeOnly(toHour, toMinute))]);

        build.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Normalize_RejectsABreakOnADayWithoutHours_OrTwoOnOneDay()
    {
        var closedDay = () => Data([new PoiOpeningBreakValue(1, new TimeOnly(11, 0), new TimeOnly(12, 0))]);
        var twice = () => Data([
            new PoiOpeningBreakValue(ThursdayDow, new TimeOnly(11, 0), new TimeOnly(12, 0)),
            new PoiOpeningBreakValue(ThursdayDow, new TimeOnly(14, 0), new TimeOnly(15, 0)),
        ]);

        closedDay.Should().Throw<ArgumentException>();
        twice.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ChangedFields_ReportsBreaks_AndTheyAffectPlanning()
    {
        var stored = Data([]);
        var requested = Data([new PoiOpeningBreakValue(ThursdayDow, new TimeOnly(11, 30), new TimeOnly(13, 30))]);

        stored.ChangedFields(requested).Should().Equal(PoiMasterDataFields.OpeningBreaks);
        stored.IsPlanningAffecting(requested).Should().BeTrue();
        PoiMasterDataFields.OpeningBreaks.Should().Be("openingBreaks");
    }

    [Fact]
    public void ApplyMasterData_AddsUpdatesAndRemovesBreaks()
    {
        var category = PoiCategory.Create("Museum", null);
        var poi = PointOfInterest.Create(category, "Bảo tàng", 16.06m, 108.22m, 42, Now);
        poi.AddOpeningHour(PoiOpeningHour.Create(ThursdayDow, new TimeOnly(7, 30), new TimeOnly(17, 0), false));

        poi.ApplyMasterData(
            poi.ToMasterData() with
            {
                OpeningBreaks = [new PoiOpeningBreakValue(ThursdayDow, new TimeOnly(11, 30), new TimeOnly(13, 30))],
            },
            category, [], Now);
        poi.OpeningBreaks.Should().ContainSingle(pause => pause.BreakStart == new TimeOnly(11, 30));

        poi.ApplyMasterData(
            poi.ToMasterData() with
            {
                OpeningBreaks = [new PoiOpeningBreakValue(ThursdayDow, new TimeOnly(12, 0), new TimeOnly(13, 0))],
            },
            category, [], Now);
        poi.OpeningBreaks.Should().ContainSingle(pause => pause.BreakStart == new TimeOnly(12, 0));

        poi.ApplyMasterData(poi.ToMasterData() with { OpeningBreaks = [] }, category, [], Now);
        poi.OpeningBreaks.Should().BeEmpty();
    }

    [Fact]
    public void OpeningIntervalsOn_SpecialDayWinsOverTheBreak()
    {
        var category = PoiCategory.Create("Museum", null);
        var poi = PointOfInterest.Create(category, "Bảo tàng", 16.06m, 108.22m, 42, Now);
        poi.AddOpeningHour(PoiOpeningHour.Create(ThursdayDow, new TimeOnly(7, 30), new TimeOnly(17, 0), false));
        poi.AddOpeningBreak(PoiOpeningBreak.Create(ThursdayDow, new TimeOnly(11, 30), new TimeOnly(13, 30)));

        poi.OpeningIntervalsOn(Thursday)!.Value.ToArray().Should().Equal(
            new OpeningInterval(new TimeOnly(7, 30), new TimeOnly(11, 30)),
            new OpeningInterval(new TimeOnly(13, 30), new TimeOnly(17, 0)));
        poi.OpeningIntervalsOn(Thursday.AddDays(1)).Should().BeNull();
    }

    [Theory]
    [InlineData(10, 0, 11, 0, false)]  // before the break
    [InlineData(11, 0, 12, 0, true)]   // across the break
    [InlineData(12, 0, 12, 30, true)]  // inside the break
    [InlineData(13, 30, 15, 0, false)] // after the break
    public void PreTripClosure_FlagsAStopOverlappingTheBreak(int fromHour, int fromMinute, int toHour, int toMinute, bool closed)
    {
        var risk = PreTripRiskRules.Closure(
            PointOfInterestStatus.Active,
            [PoiOpeningHour.Create(ThursdayDow, new TimeOnly(7, 30), new TimeOnly(17, 0), false)],
            Local(fromHour, fromMinute),
            Local(toHour, toMinute),
            [PoiOpeningBreak.Create(ThursdayDow, new TimeOnly(11, 30), new TimeOnly(13, 30))]);

        (risk?.Code == PreTripRiskRules.PoiClosedCode).Should().Be(closed);
    }

    [Fact]
    public void PreTripClosure_FlagsAClosedSpecialDay_AndAcceptsItsSpecialHours()
    {
        var hours = new[] { PoiOpeningHour.Create(ThursdayDow, new TimeOnly(7, 30), new TimeOnly(17, 0), false) };
        var poi = PointOfInterest.Create(PoiCategory.Create("Pagoda", null), "Chùa", 16.06m, 108.22m, 42, Now);
        var closed = PoiOpeningException.Create(poi, Thursday, true, null, null, "Tết", 42, Now);
        var shortDay = PoiOpeningException.Create(poi, Thursday, false, new TimeOnly(8, 0), new TimeOnly(10, 0), null, 42, Now);

        PreTripRiskRules.Closure(PointOfInterestStatus.Active, hours, Local(9, 0), Local(10, 0), null, [closed])!
            .Code.Should().Be(PreTripRiskRules.PoiClosedCode);
        PreTripRiskRules.Closure(PointOfInterestStatus.Active, hours, Local(8, 30), Local(9, 30), null, [shortDay])
            .Should().BeNull();
        PreTripRiskRules.Closure(PointOfInterestStatus.Active, hours, Local(10, 0), Local(11, 0), null, [shortDay])!
            .Code.Should().Be(PreTripRiskRules.PoiClosedCode);
    }

    [Fact]
    public void StateNow_DuringTheBreak_IsClosedAndOnBreak()
    {
        var hours = new[] { new PoiOpeningHourDto(ThursdayDow, new TimeOnly(7, 30), new TimeOnly(17, 0), false) };
        var breaks = new[] { new PoiOpeningBreakDto(ThursdayDow, new TimeOnly(11, 30), new TimeOnly(13, 30)) };

        PoiOpeningState.StateNow(hours, breaks, [], Local(12, 0)).Should().Be((false, true));
        PoiOpeningState.StateNow(hours, breaks, [], Local(10, 0)).Should().Be((true, false));
        PoiOpeningState.StateNow(hours, breaks, [(Thursday, true, null, null)], Local(10, 0))
            .Should().Be((false, false));
    }

    private static PoiMasterData Data(IEnumerable<PoiOpeningBreakValue> breaks) =>
        PoiMasterData.Normalize(
            "Bảo tàng",
            1,
            16.06m,
            108.22m,
            null,
            null,
            IndoorOutdoorType.Indoor,
            60,
            true,
            [OpenThursday],
            [],
            OpeningHoursStatus.Verified,
            breaks);

    private static DateTimeOffset Local(int hour, int minute) =>
        new(2026, 12, 10, hour, minute, 0, TimeSpan.FromHours(7));
}