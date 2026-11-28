namespace TripMate.Application.Features.PointsOfInterest.Update;

/// <summary>Metadata keys and messages specific to the Update POI failures.</summary>
public static class PoiUpdateErrorDetails
{
    public const string HasProviderLinkKey = "hasProviderLink";
    public const string CommercialServiceCountKey = "commercialServiceCount";
    public const string CategoryNotFoundMessage = "The selected POI category does not exist.";
    public const string TagsNotFoundMessage = "One or more selected POI tags do not exist.";
}