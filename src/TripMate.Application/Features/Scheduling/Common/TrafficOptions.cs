using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// Rush hours (UC-10 D3, 2026-12-22). A motorbike or car leg that leaves inside a period takes
/// <c>ceil(road minutes × factor)</c>; walking is not slowed by traffic. The route provider gives free-flow road times,
/// so this keeps planning deterministic without a traffic API. Disabled unless configured.
/// </summary>
public sealed class TrafficOptions
{
    public const decimal MinFactor = 1m;
    public const decimal MaxFactor = 3m;

    public bool Enabled { get; init; }

    public TrafficPeriod[] Periods { get; init; } = [];

    /// <summary>The largest factor of the periods that contain the local departure time; 1 outside every period.</summary>
    public decimal FactorAt(TransportMode mode, DateTimeOffset departureUtc, TimeZoneInfo timeZone)
    {
        if (!Enabled || mode is not (TransportMode.Motorbike or TransportMode.Car) || Periods.Length == 0)
        {
            return 1m;
        }

        var local = TimeZoneInfo.ConvertTime(departureUtc, timeZone);
        var day = (int)local.DayOfWeek;
        var time = TimeOnly.FromTimeSpan(local.TimeOfDay);
        var factor = 1m;
        foreach (var period in Periods)
        {
            if (period.Contains(day, time) && period.Factor > factor)
            {
                factor = period.Factor;
            }
        }

        return factor;
    }

    /// <summary>Road minutes slowed by <paramref name="factor"/>, rounded up to the next minute.</summary>
    public static int Scale(int roadMinutes, decimal factor) =>
        roadMinutes <= 0 || factor <= 1m ? roadMinutes : (int)Math.Ceiling(roadMinutes * factor);
}

/// <summary>A rush hour: the days it applies (0 = Sunday), from <see cref="From"/> (inclusive) to <see cref="To"/>.</summary>
public sealed class TrafficPeriod
{
    public int[] Days { get; init; } = [];

    public TimeOnly From { get; init; }

    public TimeOnly To { get; init; }

    public decimal Factor { get; init; } = 1m;

    public bool Contains(int dayOfWeek, TimeOnly time) =>
        Array.IndexOf(Days, dayOfWeek) >= 0 && time >= From && time < To;
}