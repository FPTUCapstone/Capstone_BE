namespace TripMate.Application.Features.PointsOfInterest.Update;

/// <summary>Metadata keys and messages specific to the Update POI failures.</summary>
public static class PoiUpdateErrorDetails
{
    public const string HasProviderLinkKey = "hasProviderLink";
    public const string CommercialServiceCountKey = "commercialServiceCount";
    public const string CategoryNotFoundMessage = "The selected POI category does not exist.";
    public const string TagsNotFoundMessage = "One or more selected POI tags do not exist.";
    public const string ExistingPoiIdKey = "existingPoiId";
    public const string PossibleDuplicateMessage = "An active POI with the same name and location already exists.";

    // Same keys as the Deactivate MSG194 mismatch, so one client dialog handles both endpoints.
    public const string MessageCodeKey = "messageCode";
    public const string ActiveItinerariesCountKey = "activeItinerariesCount";
    public const string ActiveRoutesCountKey = "activeRoutesCount";
    public const string OpenCommercialBookingsCountKey = "openCommercialBookingsCount";
    public const string ReferenceSnapshotTokenKey = "referenceSnapshotToken";
}