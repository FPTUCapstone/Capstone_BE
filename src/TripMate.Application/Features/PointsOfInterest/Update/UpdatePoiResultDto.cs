using TripMate.Application.Features.PointsOfInterest.AdminDetail;

namespace TripMate.Application.Features.PointsOfInterest.Update;

public sealed record UpdatePoiResultDto(
    string MessageCode,
    string Message,
    IReadOnlyList<string> ChangedFields,
    AdminPoiDetailDto Poi);