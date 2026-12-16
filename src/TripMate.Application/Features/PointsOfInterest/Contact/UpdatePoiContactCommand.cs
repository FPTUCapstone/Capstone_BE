using System.Text.Json.Serialization;

using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.AdminDetail;

namespace TripMate.Application.Features.PointsOfInterest.Contact;

/// <summary>
/// Replaces the public contact details (phone, website) of a point of interest. Kept apart from the
/// full-replace master-data update so clients that do not send these fields never clear them. Blank
/// values clear a field. <see cref="PoiId"/> comes from the route.
/// </summary>
public sealed record UpdatePoiContactCommand(
    string? PhoneNumber,
    string? WebsiteUrl,
    DateTimeOffset? ExpectedUpdatedAtUtc,
    PoiMapInput? GoogleMaps = null)
    : IRequest<Result<AdminPoiDetailDto>>
{
    [JsonIgnore]
    public long PoiId { get; init; }
}

public sealed record PoiMapInput([property: JsonRequired] string? Url, [property: JsonRequired] string? PlaceId);