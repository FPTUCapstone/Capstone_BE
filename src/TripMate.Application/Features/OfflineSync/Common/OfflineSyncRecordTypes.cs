namespace TripMate.Application.Features.OfflineSync.Common;

/// <summary>The record kinds this release synchronizes. Notes, photographs and check-ins are deferred (spec section 1).</summary>
public static class OfflineSyncRecordTypes
{
    public const string GpsPoint = "GpsPoint";
    public const string ItemReached = "ItemReached";
    public const string ItemSkipped = "ItemSkipped";
    public const string Departed = "Departed";
    public const string Finished = "Finished";

    public static readonly IReadOnlyList<string> Supported =
    [
        GpsPoint,
        ItemReached,
        ItemSkipped,
        Departed,
        Finished,
    ];
}