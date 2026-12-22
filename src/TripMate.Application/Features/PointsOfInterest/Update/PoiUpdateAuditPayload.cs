using System.Text.Json;

using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.Update;

/// <summary>Counts and token the admin confirmed in the MSG194 dialog before a planning-affecting update.</summary>
public sealed record PoiReferenceAcknowledgement(
    int ActiveItinerariesCount,
    int ActiveRoutesCount,
    int OpenCommercialBookingsCount,
    string ReferenceSnapshotToken);

/// <summary>Builds the BeforeData / AfterData JSON of the POI_UPDATE audit row (changed fields only).</summary>
internal static class PoiUpdateAuditPayload
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static (string BeforeData, string AfterData) Build(
        PoiMasterData before,
        PoiMasterData after,
        IReadOnlyList<string> changedFields,
        PoiReferenceAcknowledgement? acknowledged,
        IReadOnlyCollection<object>? beforePhotos = null,
        IReadOnlyCollection<object>? afterPhotos = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(changedFields);

        var beforeData = new
        {
            changes = PickChanges(before, changedFields, beforePhotos),
        };

        var afterData = new
        {
            changedFields,
            changes = PickChanges(after, changedFields, afterPhotos),
            acknowledgedReferences = acknowledged,
        };

        return (
            JsonSerializer.Serialize(beforeData, JsonOptions),
            JsonSerializer.Serialize(afterData, JsonOptions));
    }

    private static Dictionary<string, object?> PickChanges(
        PoiMasterData data,
        IReadOnlyList<string> changedFields,
        IReadOnlyCollection<object>? photos)
    {
        var changes = new Dictionary<string, object?>(changedFields.Count, StringComparer.Ordinal);
        foreach (var field in changedFields)
        {
            changes[field] = field == PoiMasterDataFields.Photos ? photos : ValueOf(data, field);
        }

        return changes;
    }

    private static object? ValueOf(PoiMasterData data, string field) =>
        field switch
        {
            PoiMasterDataFields.Name => data.Name,
            PoiMasterDataFields.CategoryId => data.CategoryId,
            PoiMasterDataFields.Latitude => data.Latitude,
            PoiMasterDataFields.Longitude => data.Longitude,
            PoiMasterDataFields.Address => data.Address,
            PoiMasterDataFields.Description => data.Description,
            PoiMasterDataFields.IndoorOutdoor => data.IndoorOutdoor.ToString(),
            PoiMasterDataFields.AverageVisitDurationMinutes => data.AverageVisitDurationMinutes,
            PoiMasterDataFields.HasShelter => data.HasShelter,
            PoiMasterDataFields.OpeningHours => data.OpeningHours.ToArray(),
            PoiMasterDataFields.TagIds => data.TagIds.Order().ToArray(),
            PoiMasterDataFields.OpeningHoursStatus => data.OpeningHoursStatus.ToString(),
            PoiMasterDataFields.OpeningBreaks => (data.OpeningBreaks ?? []).ToArray(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(field),
                field,
                "Unknown POI master-data field."),
        };
}