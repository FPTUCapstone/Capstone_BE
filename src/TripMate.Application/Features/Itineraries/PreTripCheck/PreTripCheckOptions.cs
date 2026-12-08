namespace TripMate.Application.Features.Itineraries.PreTripCheck;

/// <summary>TM-234 configuration (section <c>PreTripCheck</c>, spec P10).</summary>
public sealed class PreTripCheckOptions
{
    public const string SectionName = "PreTripCheck";

    public const int MinForecastTimeoutSeconds = 1;
    public const int MaxForecastTimeoutSeconds = 30;

    /// <summary>Distinct 0.1° forecast cells fetched for one itinerary; more than this skips the weather part.</summary>
    public const int MaxLocationCells = 5;

    /// <summary>The evening window opens at 19:00 local the day before (spec D2) and ends at local midnight.</summary>
    public static readonly TimeOnly WindowStartLocal = new(19, 0);

    /// <summary>Itineraries checked per scan, nearest first arrival first; the rest wait for the next scan (P10).</summary>
    public const int MaxItinerariesPerScan = 100;

    public static readonly TimeSpan MinScanInterval = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxScanInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// Off by default. When off, the weather part is skipped (closures are still checked on demand) and the
    /// evening job does nothing. The forecast also needs the Tomorrow integration used by <c>IDayForecastProvider</c>.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>Time budget for all forecast calls of one itinerary.</summary>
    public int ForecastTimeoutSeconds { get; init; } = 10;

    /// <summary>How often the evening job scans inside the window (P1).</summary>
    public TimeSpan ScanInterval { get; init; } = TimeSpan.FromMinutes(15);
}