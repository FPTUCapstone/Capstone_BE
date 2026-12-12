using System.Text.Json.Serialization;

using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.AdminDetail;

namespace TripMate.Application.Features.PointsOfInterest.VisitTips;

/// <summary>
/// Replaces the practical visiting tips of a point of interest. Kept apart from the full-replace
/// master-data update so clients that do not send this field never clear it. Blank text clears the tips.
/// <see cref="PoiId"/> comes from the route.
/// </summary>
public sealed record UpdatePoiVisitTipsCommand(
    string? VisitTips,
    DateTimeOffset? ExpectedUpdatedAtUtc)
    : IRequest<Result<AdminPoiDetailDto>>
{
    [JsonIgnore]
    public long PoiId { get; init; }
}
