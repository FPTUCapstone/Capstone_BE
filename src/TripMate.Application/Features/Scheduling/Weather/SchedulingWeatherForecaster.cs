using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Application.Features.Scheduling.Common;

namespace TripMate.Application.Features.Scheduling.Weather;

/// <summary>
/// Reads the hourly forecast of the places a generation may visit and turns its bad hours into
/// <see cref="WeatherPenalty"/> values (UC-10 A3). Whenever the forecast is off, too far ahead, fails or is late the
/// answer is <see cref="SchedulingWeather.None"/>: a weather failure never fails or changes a generation (W4).
/// </summary>
public sealed class SchedulingWeatherForecaster(
    IDayForecastProvider forecastProvider,
    IDateTimeProvider clock,
    IOptions<SchedulingWeatherOptions> options,
    ILogger<SchedulingWeatherForecaster> logger)
{
    private static readonly TimeSpan HourLength = TimeSpan.FromHours(1);

    /// <summary>The weather of <paramref name="input"/>, or none when the forecaster is not wired (tests, tools).</summary>
    public static Task<SchedulingWeather> LoadOrNoneAsync(
        SchedulingWeatherForecaster? forecaster,
        GenerationInput input,
        CancellationToken cancellationToken) =>
        forecaster is null
            ? Task.FromResult(SchedulingWeather.None)
            : forecaster.LoadAsync(input, cancellationToken);

    public async Task<SchedulingWeather> LoadAsync(GenerationInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return SchedulingWeather.None;
        }

        var startUtc = input.StartAtUtc;
        var endUtc = startUtc.AddMinutes(input.AvailableMinutes);
        var now = clock.UtcNow;
        if (endUtc <= now || startUtc > now.AddDays(settings.MaxLeadDays))
        {
            return SchedulingWeather.None;
        }

        // The busiest cells first, so the cap drops the cells that touch the fewest places (W6).
        var cells = input.Candidates
            .Where(SchedulingWeatherRules.Affects)
            .GroupBy(candidate => Cell.Of(candidate.Location.Latitude, candidate.Location.Longitude))
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key.Latitude)
            .ThenBy(group => group.Key.Longitude)
            .Take(settings.MaxLocationCells)
            .ToArray();
        if (cells.Length == 0)
        {
            return SchedulingWeather.None;
        }

        IReadOnlyList<HourlyForecast>?[] series;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            series = await Task.WhenAll(cells.Select(cell =>
                forecastProvider.GetHourlyAsync(cell.Key.Latitude, cell.Key.Longitude, timeout.Token)));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Scheduling weather: timeout");
            return SchedulingWeather.None;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Scheduling weather: provider-error ({ExceptionType})", exception.GetType().Name);
            return SchedulingWeather.None;
        }

        var penaltiesByPoiId = new Dictionary<long, IReadOnlyList<WeatherPenalty>>();
        for (var index = 0; index < cells.Length; index++)
        {
            var penalties = (series[index] ?? [])
                .Where(hour => hour.StartUtc + HourLength > startUtc && hour.StartUtc < endUtc)
                .Select(hour => new WeatherPenalty(
                    hour.StartUtc,
                    hour.StartUtc + HourLength,
                    SchedulingWeatherRules.HourFactor(hour, input.TimeZone, settings)))
                .Where(penalty => penalty.Factor < 1.0)
                .ToArray();
            if (penalties.Length == 0)
            {
                continue;
            }

            foreach (var candidate in cells[index])
            {
                penaltiesByPoiId[candidate.Id] = penalties;
            }
        }

        logger.LogInformation(
            "Scheduling weather: {Cells} cell(s), {Places} place(s) with bad hours",
            cells.Length,
            penaltiesByPoiId.Count);
        return penaltiesByPoiId.Count == 0 ? SchedulingWeather.None : new SchedulingWeather(penaltiesByPoiId);
    }

    /// <summary>About 11 km wide, the cell of the itinerary weather tips, so nearby places share one cached call.</summary>
    private readonly record struct Cell(decimal Latitude, decimal Longitude)
    {
        public static Cell Of(decimal latitude, decimal longitude) => new(
            Math.Round(latitude, 1, MidpointRounding.AwayFromZero),
            Math.Round(longitude, 1, MidpointRounding.AwayFromZero));
    }
}
