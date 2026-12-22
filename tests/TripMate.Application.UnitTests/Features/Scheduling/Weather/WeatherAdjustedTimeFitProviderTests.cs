using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Application.Features.Scheduling.Weather;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Weather;

public sealed class WeatherAdjustedTimeFitProviderTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    // 08:00 local on 24/12/2026: model minute 0.
    private static readonly DateTimeOffset StartUtc = new(2026, 12, 24, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Factor_VisitInsideARainyHour_MultipliesTheInnerFactor()
    {
        var provider = Create(new StubTimeFit(1.2), Penalty(60, 120, 0.6));

        provider.Factor(0, 60, 120).Should().BeApproximately(1.2 * 0.6, 1e-9);
    }

    [Fact]
    public void Factor_VisitHalfInsideARainyHour_GetsHalfThePenalty()
    {
        var provider = Create(new StubTimeFit(1.0), Penalty(60, 120, 0.6));

        // 30 of the 60 visit minutes are rainy: 1 + (0.6 - 1) * 0.5 = 0.8.
        provider.Factor(0, 30, 90).Should().BeApproximately(0.8, 1e-9);
    }

    [Fact]
    public void Factor_VisitOverTwoBadHours_MultipliesBoth()
    {
        var provider = Create(new StubTimeFit(1.0), Penalty(0, 60, 0.6), Penalty(60, 120, 0.3));

        // Half of each hour: (1 - 0.4 * 0.5) * (1 - 0.7 * 0.5) = 0.8 * 0.65.
        provider.Factor(0, 30, 90).Should().BeApproximately(0.52, 1e-9);
    }

    [Fact]
    public void Factor_VisitOutsideTheBadHours_KeepsTheInnerFactor()
    {
        var provider = Create(new StubTimeFit(1.3), Penalty(60, 120, 0.3));

        provider.Factor(0, 120, 180).Should().Be(1.3);
    }

    [Fact]
    public void Factor_NeverDropsBelowTheExistingFloor()
    {
        var provider = Create(new StubTimeFit(0.4), Penalty(0, 60, 0.3));

        provider.Factor(0, 0, 60).Should().Be(0.2);
    }

    [Fact]
    public void UpperBounds_AreTheInnerProvidersBecauseWeatherOnlyLowers()
    {
        var provider = Create(new StubTimeFit(1.0, maxFactor: 1.4, maxFactorFrom: 1.25), Penalty(0, 600, 0.3));

        provider.MaxFactor(0).Should().Be(1.4);
        provider.MaxFactorFrom(0, 0).Should().Be(1.25);
    }

    [Fact]
    public void Create_WithoutWeather_ReturnsTheInnerProviderItself()
    {
        var inner = new StubTimeFit(1.0);

        var provider = new WeatherAdjustedTimeFitProviderFactory(new StubFactory(inner), SchedulingWeather.None)
            .Create(Context());

        provider.Should().BeSameAs(inner);
    }

    [Fact]
    public void Create_WithWeatherForAnotherPlaceOnly_ReturnsTheInnerProviderItself()
    {
        var inner = new StubTimeFit(1.0);
        var weather = new SchedulingWeather(new Dictionary<long, IReadOnlyList<WeatherPenalty>>
        {
            [99] = [new WeatherPenalty(StartUtc, StartUtc.AddHours(1), 0.6)],
        });

        new WeatherAdjustedTimeFitProviderFactory(new StubFactory(inner), weather).Create(Context())
            .Should().BeSameAs(inner);
    }

    private static ITimeFitProvider Create(ITimeFitProvider inner, params (int Open, int Close, double Factor)[] penalties)
    {
        var weather = new SchedulingWeather(new Dictionary<long, IReadOnlyList<WeatherPenalty>>
        {
            [1] = penalties
                .Select(penalty => new WeatherPenalty(
                    StartUtc.AddMinutes(penalty.Open), StartUtc.AddMinutes(penalty.Close), penalty.Factor))
                .ToArray(),
        });
        return new WeatherAdjustedTimeFitProviderFactory(new StubFactory(inner), weather).Create(Context());
    }

    private static (int Open, int Close, double Factor) Penalty(int open, int close, double factor) =>
        (open, close, factor);

    private static RoutingContext Context()
    {
        var candidate = SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor);
        var input = new GenerationInput(
            StartUtc, Vietnam, new RoutePoint(16.05m, 108.20m), new RoutePoint(16.05m, 108.20m), 600,
            TransportMode.Motorbike, RestPreference.None, null, [candidate], []);
        var matrix = RouteDurationMatrix.Create(new int[,] { { 0, 10, 10 }, { 10, 0, 10 }, { 10, 10, 0 } });
        return CspItinerarySolver.CreatePrimaryContext(
            input, matrix, [candidate], new Dictionary<long, int> { [candidate.Id] = 1 }, new SchedulingGenerationOptions());
    }

    private sealed class StubTimeFit(double factor, double maxFactor = 1.5, double maxFactorFrom = 1.5) : ITimeFitProvider
    {
        public double Factor(int node, int startMin, int endMin) => factor;

        public double MaxFactor(int node) => maxFactor;

        public double MaxFactorFrom(int node, int fromMinute) => maxFactorFrom;
    }

    private sealed class StubFactory(ITimeFitProvider provider) : ITimeFitProviderFactory
    {
        public ITimeFitProvider Create(RoutingContext ctx) => provider;
    }
}
