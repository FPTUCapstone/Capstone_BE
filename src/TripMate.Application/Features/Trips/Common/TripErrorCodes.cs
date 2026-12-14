namespace TripMate.Application.Features.Trips.Common;

public static class TripErrorCodes
{
    public const string NotFound = "trip.not_found";
    public const string AccessDenied = "trip.access_denied";
    public const string LodgingUnavailable = "trip.lodging_unavailable";

    /// <summary>A place the traveler added is already on another day; metadata names the place and the day.</summary>
    public const string PlaceUsedOnAnotherDay = "trip.place_used_on_another_day";
}