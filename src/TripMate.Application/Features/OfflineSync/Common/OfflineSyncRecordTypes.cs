using TripMate.Domain.Entities;

namespace TripMate.Application.Features.OfflineSync.Common;

/// <summary>The record kinds this release synchronizes. Notes, photographs and check-ins are deferred (spec section 1).</summary>
public static class OfflineSyncRecordTypes
{
    public const string GpsPoint = OfflineSyncItem.GpsPointRecordType;
    public const string ItemReached = OfflineSyncItem.ItemReachedRecordType;
    public const string ItemSkipped = OfflineSyncItem.ItemSkippedRecordType;
    public const string Departed = OfflineSyncItem.DepartedRecordType;
    public const string Finished = OfflineSyncItem.FinishedRecordType;

    public static readonly IReadOnlyList<string> Supported =
    [
        GpsPoint,
        ItemReached,
        ItemSkipped,
        Departed,
        Finished,
    ];
}