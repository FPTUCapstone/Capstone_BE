using System.Text.Json.Serialization;

using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Common.Serialization;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Update;

/// <summary>
/// Full-replace update of a point of interest. <see cref="PoiId"/> comes from the route and is
/// never read from the request body.
/// </summary>
public sealed record UpdatePoiCommand(
    string Name,
    int CategoryId,
    decimal? Latitude,
    decimal? Longitude,
    string? Address,
    string? Description,
    [property: JsonConverter(typeof(StrictStringEnumJsonConverterFactory))]
    IndoorOutdoorType? IndoorOutdoor,
    int? AverageVisitDurationMinutes,
    bool? HasShelter,
    IReadOnlyCollection<CreatePoiOpeningHourInput>? OpeningHours,
    IReadOnlyCollection<int>? TagIds,
    DateTimeOffset? ExpectedUpdatedAtUtc,
    bool ConfirmDuplicate = false,
    string? ReferenceSnapshotToken = null,
    [property: JsonConverter(typeof(StrictStringEnumJsonConverterFactory))]
    OpeningHoursStatus? OpeningHoursStatus = null,
    IReadOnlyCollection<PoiOpeningBreakInput>? OpeningBreaks = null)
    : IRequest<Result<UpdatePoiResultDto>>
{
    public IReadOnlyCollection<long>? RetainedPhotoIds { get; init; }

    [JsonIgnore]
    public IReadOnlyList<PoiPhotoFile> Photos { get; init; } = [];

    [JsonIgnore]
    public long PoiId { get; init; }
}