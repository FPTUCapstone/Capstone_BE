using TripMate.Application.Features.Itineraries.WeatherTips;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Weather;

/// <summary>Which places the weather touches and how much one forecast hour lowers their score (UC-10 A3, W1–W2).</summary>
public static class SchedulingWeatherRules
{
    /// <summary>An outdoor place without shelter. Indoor, mixed and sheltered places keep their score.</summary>
    public static bool Affects(GenerationCandidate candidate) =>
        candidate.IndoorOutdoor == IndoorOutdoorType.Outdoor && !candidate.HasShelter;

    /// <summary>
    /// The factor of one forecast hour: a thunderstorm, else rain by probability or intensity; times the heat factor
    /// when the hour starts inside the local midday window. 1 means no change.
    /// </summary>
    public static double HourFactor(HourlyForecast hour, TimeZoneInfo timeZone, SchedulingWeatherOptions options)
    {
        ArgumentNullException.ThrowIfNull(hour);
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(options);

        var wet = hour.Thunderstorm
            ? options.ThunderstormFactor
            : hour.RainProbabilityPercent >= options.RainProbabilityPercent
                || hour.RainMmPerHour >= options.RainMmPerHour
                ? options.RainFactor
                : 1.0;

        var localStart = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(hour.StartUtc, timeZone).DateTime);
        var hot = hour.ApparentTemperatureC >= options.HeatApparentTemperatureC
            && localStart >= options.HeatStart
            && localStart < options.HeatEnd;

        return wet * (hot ? options.HeatFactor : 1.0);
    }
}
