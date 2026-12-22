using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Weather;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Weather;

public sealed class SchedulingWeatherForecasterTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);

    // 08:00 local on 24/12/2026, an 8-hour window.
    private static readonly DateTimeOffset StartUtc = new(2026, 12, 24, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task LoadAsync_RainyHourOfAnOutdoorPlace_BecomesAPenaltyOfThatPlace()
    {
        var provider = new FakeForecast().With(16.1m, 108.2m,
            SchedulingWeatherRulesTests.Hour(StartUtc.AddHours(2), probability: 80),
            SchedulingWeatherRulesTests.Hour(StartUtc.AddHours(3)));
        var beach = SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor, id: 7, latitude: 16.06m, longitude: 108.24m);

        var weather = await Forecaster(provider).LoadAsync(Input(beach), CancellationToken.None);

        weather.For(7).Should().Equal(new WeatherPenalty(StartUtc.AddHours(2), StartUtc.AddHours(3), 0.6));
    }

    [Fact]
    public async Task LoadAsync_IndoorAndShelteredPlaces_AreNeitherAskedNorPenalised()
    {
        var provider = new FakeForecast().With(16.1m, 108.2m, SchedulingWeatherRulesTests.Hour(StartUtc, storm: true));
        var museum = SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Indoor, id: 1);
        var market = SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor, hasShelter: true, id: 2);

        var weather = await Forecaster(provider).LoadAsync(Input(museum, market), CancellationToken.None);

        weather.IsEmpty.Should().BeTrue();
        provider.Calls.Should().Be(0);
    }

    [Fact]
    public async Task LoadAsync_WhenDisabled_MakesNoCall()
    {
        var provider = new FakeForecast().With(16.1m, 108.2m, SchedulingWeatherRulesTests.Hour(StartUtc, storm: true));

        var weather = await Forecaster(provider, new SchedulingWeatherOptions { Enabled = false })
            .LoadAsync(Input(SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor)), CancellationToken.None);

        weather.IsEmpty.Should().BeTrue();
        provider.Calls.Should().Be(0);
    }

    [Fact]
    public async Task LoadAsync_StartMoreThanFiveDaysAhead_MakesNoCall()
    {
        var provider = new FakeForecast();

        var weather = await Forecaster(provider).LoadAsync(
            Input(StartUtc.AddDays(6), SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor)),
            CancellationToken.None);

        weather.IsEmpty.Should().BeTrue();
        provider.Calls.Should().Be(0);
    }

    [Fact]
    public async Task LoadAsync_AsksAtMostThreeCells_BusiestFirst()
    {
        var provider = new FakeForecast();
        var candidates = new[]
        {
            Outdoor(1, 16.00m, 108.00m), Outdoor(2, 16.01m, 108.01m), Outdoor(3, 16.02m, 108.02m), // cell 16.0/108.0 ×3
            Outdoor(4, 16.30m, 108.30m), Outdoor(5, 16.31m, 108.31m),                               // cell 16.3/108.3 ×2
            Outdoor(6, 15.90m, 108.30m), Outdoor(7, 15.91m, 108.31m),                               // cell 15.9/108.3 ×2
            Outdoor(8, 15.50m, 108.50m),                                                           // cell 15.5/108.5 ×1
        };

        await Forecaster(provider).LoadAsync(Input(candidates), CancellationToken.None);

        provider.Cells.Should().BeEquivalentTo(new[] { (16.0m, 108.0m), (15.9m, 108.3m), (16.3m, 108.3m) });
    }

    [Fact]
    public async Task LoadAsync_ProviderError_GivesNoWeather()
    {
        var provider = new FakeForecast { Failure = new HttpRequestException("down") };

        var weather = await Forecaster(provider)
            .LoadAsync(Input(SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor)), CancellationToken.None);

        weather.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task LoadAsync_Timeout_GivesNoWeather()
    {
        var provider = new FakeForecast { Delay = TimeSpan.FromSeconds(30) };

        var weather = await Forecaster(provider, new SchedulingWeatherOptions { Enabled = true, TimeoutSeconds = 1 })
            .LoadAsync(Input(SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor)), CancellationToken.None);

        weather.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task LoadAsync_HoursOutsideTheWindow_AreIgnored()
    {
        var provider = new FakeForecast().With(16.1m, 108.2m,
            SchedulingWeatherRulesTests.Hour(StartUtc.AddHours(-3), storm: true),
            SchedulingWeatherRulesTests.Hour(StartUtc.AddHours(9), storm: true));

        var weather = await Forecaster(provider)
            .LoadAsync(Input(SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor)), CancellationToken.None);

        weather.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void WeightedInputs_WithWeather_WrapTheTimeFitFactory()
    {
        var candidate = SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor);
        var weather = new SchedulingWeather(new Dictionary<long, IReadOnlyList<WeatherPenalty>>
        {
            [candidate.Id] = [new WeatherPenalty(StartUtc, StartUtc.AddHours(1), 0.6)],
        });
        var factory = new WeightedRequestInputsFactory();

        factory.Create([candidate], null, Input(candidate), weather: weather).TimeFit
            .Should().BeOfType<WeatherAdjustedTimeFitProviderFactory>();
        factory.Create([candidate], null, Input(candidate), weather: SchedulingWeather.None).TimeFit
            .Should().NotBeOfType<WeatherAdjustedTimeFitProviderFactory>();
    }

    private static GenerationCandidate Outdoor(long id, decimal latitude, decimal longitude) =>
        SchedulingWeatherRulesTests.Candidate(IndoorOutdoorType.Outdoor, id: id, latitude: latitude, longitude: longitude);

    private static GenerationInput Input(params GenerationCandidate[] candidates) => Input(StartUtc, candidates);

    private static GenerationInput Input(DateTimeOffset startUtc, params GenerationCandidate[] candidates) =>
        new(startUtc, Vietnam, new RoutePoint(16.05m, 108.20m), new RoutePoint(16.05m, 108.20m), 480,
            TransportMode.Motorbike, RestPreference.None, null, candidates, []);

    private static SchedulingWeatherForecaster Forecaster(
        IDayForecastProvider provider,
        SchedulingWeatherOptions? options = null) =>
        new(provider, new FixedClock(Now), Options.Create(options ?? new SchedulingWeatherOptions { Enabled = true }),
            NullLogger<SchedulingWeatherForecaster>.Instance);

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class FakeForecast : IDayForecastProvider
    {
        private readonly Dictionary<(decimal, decimal), IReadOnlyList<HourlyForecast>> _series = [];

        public List<(decimal Latitude, decimal Longitude)> Cells { get; } = [];

        public int Calls => Cells.Count;

        public Exception? Failure { get; init; }

        public TimeSpan Delay { get; init; }

        public FakeForecast With(decimal latitude, decimal longitude, params HourlyForecast[] hours)
        {
            _series[(latitude, longitude)] = hours;
            return this;
        }

        public async Task<IReadOnlyList<HourlyForecast>?> GetHourlyAsync(
            decimal latitude,
            decimal longitude,
            CancellationToken cancellationToken)
        {
            lock (Cells)
            {
                Cells.Add((latitude, longitude));
            }

            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            if (Failure is not null)
            {
                throw Failure;
            }

            return _series.GetValueOrDefault((latitude, longitude));
        }
    }
}
