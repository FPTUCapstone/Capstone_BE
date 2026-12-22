namespace TripMate.Application.Features.PointsOfInterest.Common;

public static class PoiErrorMessages
{
    public const string AdminAccessRequired =
        "An active Staff account is required to create a POI.";
    public const string NotFound =
        "The requested point of interest was not found.";
    public const string Inactive =
        "An inactive point of interest cannot be updated.";
    public const string StaleVersion =
        "The point of interest has changed since you opened it. Reload it and try again.";
    public const string CategoryChangeBlocked =
        "The category cannot be changed while the point of interest has commercial data attached.";
    public const string PastOpeningException =
        "A special day in the past cannot be added, changed or removed.";
}