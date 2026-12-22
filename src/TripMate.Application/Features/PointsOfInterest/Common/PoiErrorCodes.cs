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
    public const string InvalidPhoto = "Poi.InvalidPhoto";
    public const string InvalidCommercialMetadata = "Poi.InvalidCommercialMetadata";
    public const string PhotoStorageUnavailable = "Poi.PhotoStorageUnavailable";
    public const string InvalidOpeningException = "Poi.InvalidOpeningException";
}