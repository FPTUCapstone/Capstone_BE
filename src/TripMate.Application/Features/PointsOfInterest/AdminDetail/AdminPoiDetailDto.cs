using System.Text.Json.Serialization;

using TripMate.Application.Common.Serialization;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Detail;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.AdminDetail;

public sealed record AdminPoiDetailDto(
    long Id,
    string Name,
    int CategoryId,
    string CategoryName,
    string? Description,
    decimal Latitude,
    decimal Longitude,
    string? Address,
    [property: JsonConverter(typeof(StrictStringEnumJsonConverterFactory))]
    IndoorOutdoorType IndoorOutdoor,
    int AverageVisitDurationMinutes,
    bool HasShelter,
    [property: JsonConverter(typeof(StrictStringEnumJsonConverterFactory))]
    PointOfInterestStatus Status,
    IReadOnlyCollection<PoiOpeningHourDto> OpeningHours,
    IReadOnlyCollection<int> TagIds,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    AdminPoiCommercialLinksDto CommercialLinks,
    AdminPoiReferencesDto References,
    IReadOnlyCollection<PoiPhotoDto> Photos,
    string? PhoneNumber = null,
    string? WebsiteUrl = null,
    string? VisitTips = null,
    string? GoogleMapsUrl = null,
    string? GooglePlaceId = null,
    string? SuggestedGoogleMapsUrl = null,
    [property: JsonConverter(typeof(StrictStringEnumJsonConverterFactory))]
    OpeningHoursStatus OpeningHoursStatus = OpeningHoursStatus.Verified,
    IReadOnlyCollection<PoiOpeningBreakDto>? OpeningBreaks = null);

public sealed record AdminPoiCommercialLinksDto(bool HasProviderLink, int CommercialServiceCount);

public sealed record AdminPoiReferencesDto(
    int ActiveItinerariesCount,
    int ActiveRoutesCount,
    int OpenCommercialBookingsCount,
    bool HasActiveReferences,
    string ReferenceSnapshotToken);