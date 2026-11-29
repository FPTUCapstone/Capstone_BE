using TripMate.Application.Features.Navigation.Common;

namespace TripMate.Application.Features.OfflineSync.Common;

public sealed record OfflineSyncResponse(
    Guid BatchId,
    string Status,
    DateTimeOffset SyncedAtUtc,
    OfflineSyncSummary Summary,
    IReadOnlyList<OfflineSyncRecordResult> Results,
    NavigationSessionResponse Session);

public sealed record OfflineSyncSummary(int Total, int Applied, int Replayed, int Conflicts, int Rejected);

/// <summary>One entry per request record, in request order. <c>Index</c> is the array position.</summary>
public sealed record OfflineSyncRecordResult(
    int Index,
    string? ClientRecordId,
    string Type,
    string Outcome,
    string? ReasonCode,
    OfflineSyncConflictResponse? Conflict);

public sealed record OfflineSyncConflictResponse(
    long ConflictId,
    string Field,
    string LocalValue,
    string ServerValue,
    string AppliedValue);

/// <summary>A stored conflict entry the Traveler can review (spec 4.2).</summary>
public sealed record OfflineSyncConflictEntry(
    long ConflictId,
    string ClientRecordId,
    string Type,
    long? ItemId,
    string Field,
    string LocalValue,
    string ServerValue,
    string AppliedValue,
    DateTimeOffset CapturedAtUtc,
    DateTimeOffset ResolvedAtUtc,
    DateTimeOffset? AcknowledgedAtUtc);