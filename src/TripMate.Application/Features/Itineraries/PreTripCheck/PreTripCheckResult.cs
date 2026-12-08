using TripMate.Application.Features.Itineraries.WeatherTips;

namespace TripMate.Application.Features.Itineraries.PreTripCheck;

/// <summary>
/// The outcome of one pre-trip check (TM-234 spec §5 and §7.1). <see cref="Stops"/> holds only stops with at least
/// one risk; <see cref="Tips"/> holds the day-level Info tips of <see cref="WeatherTipRules"/>.
/// </summary>
public sealed record PreTripCheckResult(
    long ItineraryId,
    string Date,
    bool WeatherAvailable,
    IReadOnlyList<PreTripStopRiskDto> Stops,
    IReadOnlyList<WeatherTipDto> Tips)
{
    public const string WarningOutcome = "Warning";
    public const string InfoOnlyOutcome = "InfoOnly";
    public const string NoRiskOutcome = "NoRisk";
    public const string WeatherUnavailableOutcome = "WeatherUnavailable";

    /// <summary>A flagged stop wins; without one, a missing forecast means the day could not be judged.</summary>
    public string Outcome =>
        Stops.Count > 0 ? WarningOutcome
        : !WeatherAvailable ? WeatherUnavailableOutcome
        : Tips.Count > 0 ? InfoOnlyOutcome
        : NoRiskOutcome;
}

public sealed record PreTripStopRiskDto(
    long ItineraryItemId,
    long PoiId,
    string Name,
    IReadOnlyList<PreTripRiskDto> Risks);