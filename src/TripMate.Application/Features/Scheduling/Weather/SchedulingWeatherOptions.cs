using Microsoft.Extensions.Options;

namespace TripMate.Application.Features.Scheduling.Weather;

/// <summary>
/// Weather at planning time (UC-10 A3, 22/12/2026): an outdoor place without shelter scores lower during hours with
/// rain, a thunderstorm or midday heat. It also needs <c>Tomorrow:Enabled</c> and its API key, the forecast the
/// itinerary weather tips read.
/// </summary>
public sealed class SchedulingWeatherOptions
{
    public const string SectionName = "SchedulingWeather";
    public const int MinTimeoutSeconds = 1;
    public const int MaxTimeoutSeconds = 10;

    /// <summary>Off in code; <c>appsettings.json</c> turns it on.</summary>
    public bool Enabled { get; init; }

    /// <summary>Time budget for every forecast call of one generation.</summary>
    public int TimeoutSeconds { get; init; } = 3;

    /// <summary>The hourly forecast covers about five days; a later start is planned without it.</summary>
    public int MaxLeadDays { get; init; } = 5;

    /// <summary>Forecast cells read per generation, the cells with the most affected places first.</summary>
    public int MaxLocationCells { get; init; } = 3;

    public double RainProbabilityPercent { get; init; } = 60;

    public double RainMmPerHour { get; init; } = 2;

    public double RainFactor { get; init; } = 0.6;

    public double ThunderstormFactor { get; init; } = 0.3;

    public double HeatApparentTemperatureC { get; init; } = 37;

    /// <summary>A hot hour counts when it starts at or after this local time...</summary>
    public TimeOnly HeatStart { get; init; } = new(11, 0);

    /// <summary>...and before this one.</summary>
    public TimeOnly HeatEnd { get; init; } = new(15, 0);

    public double HeatFactor { get; init; } = 0.8;
}

public sealed class SchedulingWeatherOptionsValidator : IValidateOptions<SchedulingWeatherOptions>
{
    public ValidateOptionsResult Validate(string? name, SchedulingWeatherOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.TimeoutSeconds is < SchedulingWeatherOptions.MinTimeoutSeconds
            or > SchedulingWeatherOptions.MaxTimeoutSeconds)
        {
            failures.Add($"{nameof(options.TimeoutSeconds)} must be between 1 and 10 seconds.");
        }

        if (options.MaxLeadDays < 0)
        {
            failures.Add($"{nameof(options.MaxLeadDays)} must be non-negative.");
        }

        if (options.MaxLocationCells < 1)
        {
            failures.Add($"{nameof(options.MaxLocationCells)} must be at least 1.");
        }

        AddFactorFailure(failures, nameof(options.RainFactor), options.RainFactor);
        AddFactorFailure(failures, nameof(options.ThunderstormFactor), options.ThunderstormFactor);
        AddFactorFailure(failures, nameof(options.HeatFactor), options.HeatFactor);

        if (options.RainProbabilityPercent is < 0 or > 100)
        {
            failures.Add($"{nameof(options.RainProbabilityPercent)} must be between 0 and 100.");
        }

        if (options.RainMmPerHour < 0)
        {
            failures.Add($"{nameof(options.RainMmPerHour)} must be non-negative.");
        }

        if (options.HeatEnd <= options.HeatStart)
        {
            failures.Add($"{nameof(options.HeatEnd)} must be later than {nameof(options.HeatStart)}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    // A weather factor only lowers a score: it lies in (0, 1].
    private static void AddFactorFailure(List<string> failures, string name, double value)
    {
        if (!double.IsFinite(value) || value <= 0 || value > 1)
        {
            failures.Add($"{name} must be greater than 0 and at most 1.");
        }
    }
}
