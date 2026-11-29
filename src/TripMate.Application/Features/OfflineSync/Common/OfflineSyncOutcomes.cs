using TripMate.Domain.Entities;

namespace TripMate.Application.Features.OfflineSync.Common;

public static class OfflineSyncOutcomes
{
    public const string Applied = OfflineSyncItem.AppliedOutcome;
    public const string Replayed = OfflineSyncItem.ReplayedOutcome;
    public const string Conflict = OfflineSyncItem.ConflictOutcome;
    public const string Rejected = OfflineSyncItem.RejectedOutcome;
}