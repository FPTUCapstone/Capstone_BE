using FluentAssertions;

using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Weather;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Weather;

public sealed class SchedulingWeatherRulesTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    // 09:00 local (UTC+7) on 24/12/2026.
    private static readonly DateTimeOffset MorningUtc = new(2026, 12, 24, 2, 0, 0, TimeSpan.Zero);

    // 12:00 local.
    private static readonly DateTimeOffset NoonUtc = new(2026, 12, 24, 5, 0, 0, TimeSpan.Zero);

    private static readonly SchedulingWeatherOptions Options = new();

    [Fact]
    public void HourFactor_ClearHour_IsOne() =>
        SchedulingWeatherRules.HourFactor(Hour(MorningUtc), Vietnam, Options).Should().Be(1.0);

    [Fact]
    public void HourFactor_Thunderstorm_IsPointThree() =>
        SchedulingWeatherRules.HourFactor(Hour(MorningUtc, probability: 90, rain: 5, storm: true), Vietnam, Options)
            .Should().Be(0.3);

    [Theory]
    [InlineData(60, 0)]
    [InlineData(10, 2)]
    public void HourFactor_RainByProbabilityOrIntensity_IsPointSix(double probability, double rain) =>
        SchedulingWeatherRules.HourFactor(Hour(MorningUtc, probability: probability, rain: rain), Vietnam, Options)
            .Should().Be(0.6);

    [Fact]
    public void HourFactor_JustBelowRainThresholds_IsOne() =>
        SchedulingWeatherRules.HourFactor(Hour(MorningUtc, probability: 59.9, rain: 1.99), Vietnam, Options)
            .Should().Be(1.0);

    [Fact]
    public void HourFactor_HotHourAtNoon_IsPointEight() =>
        SchedulingWeatherRules.HourFactor(Hour(NoonUtc, apparent: 37), Vietnam, Options).Should().Be(0.8);

    [Theory]
    [InlineData(10)] // 10:00 local starts before the hot window
    [InlineData(15)] // 15:00 local starts at its end
    public void HourFactor_HotHourOutsideMidday_IsOne(int localHour)
    {
        var start = new DateTimeOffset(2026, 12, 24, localHour, 0, 0, TimeSpan.FromHours(7)).ToUniversalTime();

        SchedulingWeatherRules.HourFactor(Hour(start, apparent: 40), Vietnam, Options).Should().Be(1.0);
    }

    [Fact]
    public void HourFactor_RainyAndHot_Multiplies() =>
        SchedulingWeatherRules.HourFactor(Hour(NoonUtc, probability: 80, apparent: 38), Vietnam, Options)
            .Should().BeApproximately(0.48, 1e-9);

    [Fact]
    public void Affects_OnlyOutdoorPlacesWithoutShelter()
    {
        SchedulingWeatherRules.Affects(Candidate(IndoorOutdoorType.Outdoor, hasShelter: false)).Should().BeTrue();
        SchedulingWeatherRules.Affects(Candidate(IndoorOutdoorType.Outdoor, hasShelter: true)).Should().BeFalse();
        SchedulingWeatherRules.Affects(Candidate(IndoorOutdoorType.Indoor, hasShelter: false)).Should().BeFalse();
        SchedulingWeatherRules.Affects(Candidate(IndoorOutdoorType.Mixed, hasShelter: false)).Should().BeFalse();
    }

    [Fact]
    public void Validator_AcceptsDefaults() =>
        new SchedulingWeatherOptionsValidator().Validate(null, new SchedulingWeatherOptions()).Succeeded
            .Should().BeTrue();

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.1)]
    public void Validator_RejectsAFactorOutsideZeroToOne(double factor) =>
        new SchedulingWeatherOptionsValidator()
            .Validate(null, new SchedulingWeatherOptions { RainFactor = factor }).Failed.Should().BeTrue();

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void Validator_RejectsATimeoutOutsideOneToTenSeconds(int seconds) =>
        new SchedulingWeatherOptionsValidator()
            .Validate(null, new SchedulingWeatherOptions { TimeoutSeconds = seconds }).Failed.Should().BeTrue();

    [Fact]
    public void Validator_RejectsAHeatWindowThatEndsBeforeItStarts() =>
        new SchedulingWeatherOptionsValidator()
            .Validate(null, new SchedulingWeatherOptions { HeatStart = new TimeOnly(15, 0), HeatEnd = new TimeOnly(11, 0) })
            .Failed.Should().BeTrue();

    internal static HourlyForecast Hour(
        DateTimeOffset startUtc,
        double probability = 0,
        double rain = 0,
        double apparent = 30,
        bool storm = false) =>
        new(startUtc, apparent - 2, apparent, probability, rain, 5, 3, storm);

    internal static GenerationCandidate Candidate(
        IndoorOutdoorType indoorOutdoor,
        bool hasShelter = false,
        long id = 1,
        decimal latitude = 16.06m,
        decimal longitude = 108.22m) =>
        new(id, $"POI {id}", new RoutePoint(latitude, longitude), 60, null, [],
            HasShelter: hasShelter, IndoorOutdoor: indoorOutdoor);
}
