using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.Common;

/// <summary>
/// A visit the traveler wants in the itinerary, in order. <paramref name="TransportModeToNext"/> overrides the
/// trip transport mode for the leg to the next stop; null keeps the trip mode. <paramref name="StayMinutes"/> is the
/// stay the traveler typed for this stop (never shortened); null keeps the place's usual stay.
/// </summary>
public sealed record ItineraryStop(long PoiId, TransportMode? TransportModeToNext = null, int? StayMinutes = null)
{
    public const int MinStayMinutes = 15;
    public const int MaxStayMinutes = 600;
}

/// <summary>Why a stop does not fit the itinerary.</summary>
public static class StopInfeasibilityReasons
{
    public const string Inactive = "Inactive";
    public const string NoOpeningHours = "NoOpeningHours";
    public const string OutsideRadius = "OutsideRadius";
    public const string ClosedAtArrival = "ClosedAtArrival";

    /// <summary>The place has no opening hours at all on the day of the trip. Only the scheduling preview reports it.</summary>
    public const string ClosedThatDay = "ClosedThatDay";
    public const string ExceedsEndTime = "ExceedsEndTime";
    public const string ExceedsBudget = "ExceedsBudget";
    public const string Unreachable = "Unreachable";
    public const string UnknownCost = "UnknownCost";
    public const string Accommodation = "Accommodation";
}

/// <summary>The first stop that breaks an ordered itinerary and by how much.</summary>
public sealed record StopInfeasibility(
    long PoiId,
    string Reason,
    DateTimeOffset? PlannedArrival = null,
    TimeOnly? ClosesAt = null,
    int? OverflowMinutes = null,
    decimal? OverflowVnd = null)
{
    public IReadOnlyDictionary<string, object?> ToErrorMetadata() => new Dictionary<string, object?>
    {
        ["poiId"] = PoiId,
        ["reason"] = Reason,
        ["plannedArrival"] = PlannedArrival,
        ["closesAt"] = ClosesAt?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        ["overflowMinutes"] = OverflowMinutes,
        ["overflowVnd"] = OverflowVnd,
    };
}