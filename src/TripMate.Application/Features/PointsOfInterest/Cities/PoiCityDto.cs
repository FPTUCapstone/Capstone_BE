namespace TripMate.Application.Features.PointsOfInterest.Cities;

/// <summary>An Explore filter area with its Active POI count and the mean POI position.</summary>
public sealed record PoiCityDto(
    string City,
    int PoiCount,
    decimal CenterLatitude,
    decimal CenterLongitude);
