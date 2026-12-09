using TripMate.Application.Features.Itineraries.WeatherTips;

namespace TripMate.Application.Features.Itineraries.PreTripCheck;

/// <summary>
/// Response of <c>GET /itineraries/{id}/pre-trip-check</c> (TM-234 spec §7.1), computed on demand for the current
/// version. <see cref="Date"/> is <c>null</c> and the lists are empty when nothing was checked: the itinerary is not
/// Active, is a booked tour, is over, or has no timed visit stop. <see cref="Stops"/> holds only flagged stops.
/// </summary>
public sealed record ItineraryPreTripCheckDto(
    long ItineraryId,
    string? Date,
    string TimeZoneId,
    DateTimeOffset CheckedAtUtc,
    bool WeatherAvailable,
    IReadOnlyList<PreTripStopRiskDto> Stops,
    IReadOnlyList<WeatherTipDto> Tips);