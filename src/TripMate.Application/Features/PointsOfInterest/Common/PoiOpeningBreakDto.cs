namespace TripMate.Application.Features.PointsOfInterest.Common;

/// <summary>The lunch break of one weekday (UC-52 batch D).</summary>
public sealed record PoiOpeningBreakDto(int DayOfWeek, TimeOnly BreakStart, TimeOnly BreakEnd);