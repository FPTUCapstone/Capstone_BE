using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using TripMate.Application.Features.Itineraries.PreTripCheck;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class PreTripCheckEvaluatorTests
{
    private const long TravelerId = 7;

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    // Thursday 10/12/2026 09:00 local (UTC+7).
    private static readonly DateTimeOffset Morning = new(2026, 12, 10, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Evaluate_OutdoorStopInAStorm_IsFlagged()
    {
        await using var db = CreateDbContext();
        var (itinerary, items) = await SeedAsync(db, Stop(IndoorOutdoorType.Outdoor));
        var provider = new FakeDayForecastProvider().WithSeries(16.1m, 108.2m, [Hour(Morning, thunderstorm: true)]);

        var result = await CreateEvaluator(db, provider).EvaluateAsync(itinerary, CancellationToken.None);

        result!.Date.Should().Be("2026-12-10");
        result.WeatherAvailable.Should().BeTrue();
        result.Outcome.Should().Be(PreTripCheckResult.WarningOutcome);
        result.Stops.Should().ContainSingle();
        result.Stops[0].ItineraryItemId.Should().Be(items[0]);
        result.Stops[0].Risks.Select(risk => risk.Code).Should().Equal(PreTripRiskRules.StormCode);
    }

    [Theory]
    [InlineData(IndoorOutdoorType.Indoor)]
    [InlineData(IndoorOutdoorType.Mixed)]
    public async Task Evaluate_NonOutdoorStopInAStorm_IsNotFlagged(IndoorOutdoorType kind)
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db, Stop(kind));
        var provider = new FakeDayForecastProvider().WithSeries(16.1m, 108.2m, [Hour(Morning, thunderstorm: true)]);

        var result = await CreateEvaluator(db, provider).EvaluateAsync(itinerary, CancellationToken.None);

        result!.Stops.Should().BeEmpty();
        // The storm is not repeated as a day tip: tips are Info only.
        result.Tips.Should().NotContain(tip => tip.Severity == WeatherTipRules.WarningSeverity);
        result.Outcome.Should().Be(PreTripCheckResult.NoRiskOutcome);
    }

    [Fact]
    public async Task Evaluate_InactivePoiWithProviderDown_StillFlagsTheClosure()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db, Stop(IndoorOutdoorType.Indoor, inactive: true));
        var provider = new FakeDayForecastProvider { Failure = new HttpRequestException("503") };

        var result = await CreateEvaluator(db, provider).EvaluateAsync(itinerary, CancellationToken.None);

        result!.WeatherAvailable.Should().BeFalse();
        result.Outcome.Should().Be(PreTripCheckResult.WarningOutcome);
        result.Stops.Single().Risks.Single().Code.Should().Be(PreTripRiskRules.PoiInactiveCode);
    }

    [Fact]
    public async Task Evaluate_StopOutsideOpeningHours_IsFlaggedClosed()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db, Stop(IndoorOutdoorType.Indoor, openFrom: 13, openTo: 17));
        var provider = new FakeDayForecastProvider().WithSeries(16.1m, 108.2m, [Hour(Morning)]);

        var result = await CreateEvaluator(db, provider).EvaluateAsync(itinerary, CancellationToken.None);

        result!.Stops.Single().Risks.Single().Code.Should().Be(PreTripRiskRules.PoiClosedCode);
    }

    [Fact]
    public async Task Evaluate_InfoOnlyWeather_ReturnsInfoOnlyOutcome()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db, Stop(IndoorOutdoorType.Outdoor));
        var provider = new FakeDayForecastProvider().WithSeries(16.1m, 108.2m, [Hour(Morning, uv: 9)]);

        var result = await CreateEvaluator(db, provider).EvaluateAsync(itinerary, CancellationToken.None);

        result!.Outcome.Should().Be(PreTripCheckResult.InfoOnlyOutcome);
        result.Tips.Select(tip => tip.Code).Should().Equal("weather_tip.uv");
    }

    [Fact]
    public async Task Evaluate_CalmDay_ReturnsNoRisk()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db, Stop(IndoorOutdoorType.Outdoor));
        var provider = new FakeDayForecastProvider().WithSeries(16.1m, 108.2m, [Hour(Morning)]);

        var result = await CreateEvaluator(db, provider).EvaluateAsync(itinerary, CancellationToken.None);

        result!.Outcome.Should().Be(PreTripCheckResult.NoRiskOutcome);
        result.Stops.Should().BeEmpty();
        result.Tips.Should().BeEmpty();
    }

    [Fact]
    public async Task Evaluate_ForecastMissingAStopHour_IsWeatherUnavailable()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db, Stop(IndoorOutdoorType.Outdoor, hours: 2));
        var provider = new FakeDayForecastProvider().WithSeries(16.1m, 108.2m, [Hour(Morning, thunderstorm: true)]);

        var result = await CreateEvaluator(db, provider).EvaluateAsync(itinerary, CancellationToken.None);

        result!.WeatherAvailable.Should().BeFalse();
        result.Outcome.Should().Be(PreTripCheckResult.WeatherUnavailableOutcome);
        result.Stops.Should().BeEmpty();
    }

    [Fact]
    public async Task Evaluate_WhenDisabled_SkipsWeatherButChecksClosures()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db, Stop(IndoorOutdoorType.Outdoor, inactive: true));
        var provider = new FakeDayForecastProvider().WithSeries(16.1m, 108.2m, [Hour(Morning, thunderstorm: true)]);

        var result = await CreateEvaluator(db, provider, enabled: false).EvaluateAsync(itinerary, CancellationToken.None);

        provider.Calls.Should().BeEmpty();
        result!.WeatherAvailable.Should().BeFalse();
        result.Stops.Single().Risks.Select(risk => risk.Code).Should().Equal(PreTripRiskRules.PoiInactiveCode);
    }

    [Fact]
    public async Task Evaluate_CallsTheProviderOncePerCell()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db,
            Stop(IndoorOutdoorType.Outdoor, latitude: 16.04m, longitude: 108.21m),
            Stop(IndoorOutdoorType.Outdoor, latitude: 16.01m, longitude: 108.19m, offsetHours: 1),
            Stop(IndoorOutdoorType.Outdoor, latitude: 16.06m, longitude: 108.19m, offsetHours: 2));
        var provider = new FakeDayForecastProvider().WithSeries(16.0m, 108.2m,
            [Hour(Morning), Hour(Morning.AddHours(2)), Hour(Morning.AddHours(1))]);
        provider.WithSeries(16.1m, 108.2m, [Hour(Morning), Hour(Morning.AddHours(2))]);

        await CreateEvaluator(db, provider).EvaluateAsync(itinerary, CancellationToken.None);

        provider.Calls.Should().HaveCount(2);
        provider.Calls.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Evaluate_ProviderSlowerThanTheTimeout_IsWeatherUnavailable()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db, Stop(IndoorOutdoorType.Outdoor, inactive: true));
        var provider = new FakeDayForecastProvider { WaitForCancellation = true };

        var result = await CreateEvaluator(db, provider, timeoutSeconds: 1).EvaluateAsync(itinerary, CancellationToken.None);

        result!.WeatherAvailable.Should().BeFalse();
        result.Stops.Single().Risks.Single().Code.Should().Be(PreTripRiskRules.PoiInactiveCode);
    }

    [Fact]
    public async Task Evaluate_WhenCallerCancels_Propagates()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db, Stop(IndoorOutdoorType.Outdoor));
        var provider = new FakeDayForecastProvider { WaitForCancellation = true };
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var act = () => CreateEvaluator(db, provider).EvaluateAsync(itinerary, source.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Evaluate_ItineraryWithoutTimedVisits_ReturnsNull()
    {
        await using var db = CreateDbContext();
        var (itinerary, _) = await SeedAsync(db);

        var result = await CreateEvaluator(db, new FakeDayForecastProvider()).EvaluateAsync(itinerary, CancellationToken.None);

        result.Should().BeNull();
    }

    [Fact]
    public async Task Evaluate_PlanCrossingMidnight_UsesLocalDateOfFirstStop()
    {
        await using var db = CreateDbContext();
        // 23:30 local on 10/12 is 16:30 UTC.
        var late = new DateTimeOffset(2026, 12, 10, 16, 30, 0, TimeSpan.Zero);
        var (itinerary, _) = await SeedAsync(db, Stop(IndoorOutdoorType.Indoor, arrival: late));
        var provider = new FakeDayForecastProvider().WithSeries(16.1m, 108.2m,
            [Hour(new DateTimeOffset(2026, 12, 10, 16, 0, 0, TimeSpan.Zero))]);

        var result = await CreateEvaluator(db, provider).EvaluateAsync(itinerary, CancellationToken.None);

        result!.Date.Should().Be("2026-12-10");
    }

    private static TestDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static PreTripCheckEvaluator CreateEvaluator(
        TestDbContext db, FakeDayForecastProvider provider, bool enabled = true, int timeoutSeconds = 10) =>
        new(db, provider,
            Options.Create(new PreTripCheckOptions { Enabled = enabled, ForecastTimeoutSeconds = timeoutSeconds }),
            NullLogger<PreTripCheckEvaluator>.Instance);

    private static StopSeed Stop(
        IndoorOutdoorType kind,
        bool inactive = false,
        int? openFrom = null,
        int? openTo = null,
        decimal latitude = 16.05m,
        decimal longitude = 108.20m,
        int offsetHours = 0,
        int hours = 1,
        DateTimeOffset? arrival = null)
    {
        var start = (arrival ?? Morning).AddHours(offsetHours);
        return new StopSeed(kind, inactive, openFrom, openTo, latitude, longitude, start, start.AddHours(hours));
    }

    private static async Task<(long ItineraryId, long[] ItemIds)> SeedAsync(TestDbContext db, params StopSeed[] stops)
    {
        var category = PoiCategory.Create("PreTrip", null);
        db.PoiCategories.Add(category);
        await db.SaveChangesAsync();

        var itinerary = Itinerary.CreateManual(TravelerId, "PreTrip", Itinerary.ActiveStatus, Now);
        var sequence = 1;
        foreach (var stop in stops)
        {
            var poi = PointOfInterest.Create(category, $"POI {sequence}", stop.Latitude, stop.Longitude, TravelerId, Now);
            poi.ReviewIndoorOutdoor(stop.Kind, Now);
            if (stop.OpenFrom is { } from && stop.OpenTo is { } to)
            {
                poi.AddOpeningHour(PoiOpeningHour.Create(
                    (byte)DayOfWeek.Thursday, new TimeOnly(from, 0), new TimeOnly(to, 0), isClosed: false));
            }

            if (stop.Inactive)
            {
                poi.TryDeactivate(Now);
            }

            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();
            itinerary.AddItem(ItineraryItem.CreateVisit(sequence++, poi.Id, stop.Arrival, stop.Departure, false, 0m, null));
        }

        db.Itineraries.Add(itinerary);
        await db.SaveChangesAsync();
        var itemIds = await db.ItineraryItems
            .Where(item => item.ItineraryId == itinerary.Id)
            .OrderBy(item => item.SequenceNo)
            .Select(item => item.Id)
            .ToArrayAsync();
        return (itinerary.Id, itemIds);
    }

    private static HourlyForecast Hour(DateTimeOffset start, bool thunderstorm = false, double uv = 0) =>
        new(start, 25, 25, 0, 0, uv, 0, thunderstorm);

    private sealed record StopSeed(
        IndoorOutdoorType Kind,
        bool Inactive,
        int? OpenFrom,
        int? OpenTo,
        decimal Latitude,
        decimal Longitude,
        DateTimeOffset Arrival,
        DateTimeOffset Departure);

    private sealed class FakeDayForecastProvider : IDayForecastProvider
    {
        private readonly Dictionary<(decimal, decimal), IReadOnlyList<HourlyForecast>?> series = [];

        public List<(decimal Latitude, decimal Longitude)> Calls { get; } = [];

        public Exception? Failure { get; init; }

        public bool WaitForCancellation { get; init; }

        public FakeDayForecastProvider WithSeries(decimal latitude, decimal longitude, IReadOnlyList<HourlyForecast>? hours)
        {
            series[(latitude, longitude)] = hours;
            return this;
        }

        public async Task<IReadOnlyList<HourlyForecast>?> GetHourlyAsync(
            decimal latitude, decimal longitude, CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                Calls.Add((latitude, longitude));
            }

            if (Failure is not null)
            {
                throw Failure;
            }

            if (WaitForCancellation)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return series.GetValueOrDefault((latitude, longitude));
        }
    }
}