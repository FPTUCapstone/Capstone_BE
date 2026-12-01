namespace TripMate.Api.Common;

public static class TourItineraryWarningsRateLimiter
{
    public const string PolicyName = "tour-itinerary-warnings";
    public const int PermitLimit = 60;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
}
