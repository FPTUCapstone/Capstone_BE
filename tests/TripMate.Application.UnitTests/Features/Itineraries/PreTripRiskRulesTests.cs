using FluentAssertions;

using TripMate.Application.Features.Itineraries.PreTripCheck;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class PreTripRiskRulesTests
{
    // Thursday 10/12/2026 09:00 local (UTC+7) is 02:00 UTC.
    private static readonly DateTimeOffset NineLocal = new(2026, 12, 10, 2, 0, 0, TimeSpan.Zero);
    private const byte Thursday = (byte)DayOfWeek.Thursday;

    [Fact]
    public void IsStorm_Thunderstorm_IsStorm() =>
        PreTripRiskRules.IsStorm([Hour(thunderstorm: true)]).Should().BeTrue();

    [Fact]
    public void IsStorm_HeavyRainAtThreshold_IsStorm() =>
        PreTripRiskRules.IsStorm([Hour(), Hour(rainMm: WeatherTipRules.StormRainMmPerHour)]).Should().BeTrue();

    [Fact]
    public void IsStorm_RainJustBelowThreshold_IsNotStorm() =>
        PreTripRiskRules.IsStorm([Hour(rainMm: 3.9)]).Should().BeFalse();

    [Fact]
    public void Closure_InactivePoi_IsInactiveEvenWithoutHours()
    {
        var risk = PreTripRiskRules.Closure(PointOfInterestStatus.Inactive, [], NineLocal, NineLocal.AddHours(1));

        risk!.Code.Should().Be(PreTripRiskRules.PoiInactiveCode);
        risk.Severity.Should().Be(PreTripRiskRules.WarningSeverity);
    }

    [Fact]
    public void Closure_UnknownHoursForThatDay_IsNull() =>
        PreTripRiskRules.Closure(PointOfInterestStatus.Active,
                [Hours((byte)DayOfWeek.Monday, 8, 17)], NineLocal, NineLocal.AddHours(1))
            .Should().BeNull();

    [Fact]
    public void Closure_ClosedAllDay_IsClosed() =>
        PreTripRiskRules.Closure(PointOfInterestStatus.Active,
                [PoiOpeningHour.Create(Thursday, null, null, isClosed: true)], NineLocal, NineLocal.AddHours(1))!
            .Code.Should().Be(PreTripRiskRules.PoiClosedCode);

    [Fact]
    public void Closure_WithinOpeningHours_IsNull() =>
        PreTripRiskRules.Closure(PointOfInterestStatus.Active, [Hours(Thursday, 8, 17)], NineLocal, NineLocal.AddHours(2))
            .Should().BeNull();

    [Fact]
    public void Closure_ArrivalBeforeOpening_IsClosed() =>
        PreTripRiskRules.Closure(PointOfInterestStatus.Active, [Hours(Thursday, 10, 17)], NineLocal, NineLocal.AddHours(2))!
            .Code.Should().Be(PreTripRiskRules.PoiClosedCode);

    [Fact]
    public void Closure_DepartureAfterClosing_IsClosed() =>
        PreTripRiskRules.Closure(PointOfInterestStatus.Active, [Hours(Thursday, 8, 10)], NineLocal, NineLocal.AddHours(2))!
            .Code.Should().Be(PreTripRiskRules.PoiClosedCode);

    [Fact]
    public void Closure_DepartureExactlyAtClosing_IsNull() =>
        PreTripRiskRules.Closure(PointOfInterestStatus.Active, [Hours(Thursday, 8, 11)], NineLocal, NineLocal.AddHours(2))
            .Should().BeNull();

    [Fact]
    public void Closure_ArrivalAtOrAfterClosing_IsClosed() =>
        PreTripRiskRules.Closure(PointOfInterestStatus.Active, [Hours(Thursday, 6, 9)], NineLocal, NineLocal.AddHours(1))!
            .Code.Should().Be(PreTripRiskRules.PoiClosedCode);

    [Fact]
    public void Closure_VisitRunningPastMidnight_IsClosed()
    {
        // Arrival 16:00 local, departure 00:30 the next day: past any same-day closing time.
        var arrival = NineLocal.AddHours(7);

        PreTripRiskRules.Closure(PointOfInterestStatus.Active, [Hours(Thursday, 8, 23)], arrival, arrival.AddHours(8.5))!
            .Code.Should().Be(PreTripRiskRules.PoiClosedCode);
    }

    [Fact]
    public void Storm_HasWarningCodeAndVietnameseText()
    {
        var risk = PreTripRiskRules.Storm();

        risk.Code.Should().Be(PreTripRiskRules.StormCode);
        risk.Severity.Should().Be(PreTripRiskRules.WarningSeverity);
        risk.Text.Should().NotBeNullOrWhiteSpace();
    }

    private static PoiOpeningHour Hours(byte day, int open, int close) =>
        PoiOpeningHour.Create(day, new TimeOnly(open, 0), new TimeOnly(close, 0), isClosed: false);

    private static HourlyForecast Hour(double rainMm = 0, bool thunderstorm = false) =>
        new(NineLocal, 25, 25, 0, rainMm, 0, 0, thunderstorm);
}