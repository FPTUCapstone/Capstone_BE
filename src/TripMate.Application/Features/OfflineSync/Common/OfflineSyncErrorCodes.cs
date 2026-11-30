namespace TripMate.Application.Features.OfflineSync.Common;

/// <summary>Request-level failures of UC-70. Session and access errors keep the <c>navigation.</c> codes.</summary>
public static class OfflineSyncErrorCodes
{
    public const string BatchTooLarge = "offline_sync.batch_too_large";
    public const string BatchIdConflict = "offline_sync.batch_id_conflict";
    public const string ConflictNotFound = "offline_sync.conflict_not_found";
}