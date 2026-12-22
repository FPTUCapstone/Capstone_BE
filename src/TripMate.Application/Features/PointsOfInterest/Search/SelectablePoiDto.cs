namespace TripMate.Application.Features.PointsOfInterest.Search;

public sealed record SelectablePoiDto(
    long Id,
    string Name,
    string CategoryName,
    string? Address,
    decimal Latitude,
    decimal Longitude,
    int AverageVisitDurationMinutes,
    decimal? EstimatedVisitCost,
    bool OpeningHoursKnown,
    bool HasShelter,
    /// <summary>Opening time on the visit day (today in Asia/Ho_Chi_Minh when none is given), null when unknown or closed all day.</summary>
    TimeOnly? TodayOpenTime = null,
    /// <summary>Closing time on the visit day (today in Asia/Ho_Chi_Minh when none is given), null when unknown or closed all day.</summary>
    TimeOnly? TodayCloseTime = null,
    /// <summary>True when the POI is explicitly closed on the visit day (IsClosed=true for that day-of-week).</summary>
    bool? IsClosedToday = null);

public sealed record SelectablePoiSearchResult(
    IReadOnlyCollection<SelectablePoiDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int? HiddenFavoriteCount = null);