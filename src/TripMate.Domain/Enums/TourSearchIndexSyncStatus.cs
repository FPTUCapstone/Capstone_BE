namespace TripMate.Domain.Enums;

/// <summary>
/// Matches the commerce.TourSearchIndexOutbox.sync_status SQL check constraint.
/// </summary>
public enum TourSearchIndexSyncStatus
{
    Pending = 1,
    InProgress = 2,
    Completed = 3,
    Exhausted = 4,
}