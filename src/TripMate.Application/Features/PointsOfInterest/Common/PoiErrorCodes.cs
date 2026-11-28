namespace TripMate.Application.Features.PointsOfInterest.Common;

public static class PoiErrorCodes
{
    public const string AdminAccessRequired = "Poi.AdminAccessRequired";
    public const string ReferenceNotFound = "Poi.ReferenceNotFound";
    public const string PossibleDuplicate = "Poi.PossibleDuplicate";
    public const string NotFound = "Poi.NotFound";
    public const string Inactive = "Poi.Inactive";
    public const string StaleVersion = "Poi.StaleVersion";
    public const string CategoryChangeBlocked = "Poi.CategoryChangeBlocked";
}