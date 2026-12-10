namespace TripMate.Api.Controllers.V1.Requests;

/// <summary>Optional body for reach and skip; omitted or null uses the server clock.</summary>
public sealed record NavigationProgressRequest(DateTimeOffset? OccurredAtUtc);

/// <summary>Body for leaving the Exploring phase; <c>state</c> must be <c>Navigating</c>.</summary>
public sealed record DepartNavigationSessionRequest(string? State, DateTimeOffset? OccurredAtUtc);

/// <summary>UC-70: one upload of the records the device captured while it was offline.</summary>
public sealed record OfflineSyncRequest(
    Guid BatchId,
    string? DeviceId,
    IReadOnlyList<OfflineSyncRecordRequest>? Records);

/// <summary>
/// One offline record. <c>type</c> is GpsPoint, ItemReached, ItemSkipped, Departed, Finished, Note or Photo;
/// every field is optional at the wire level because a missing field rejects that record, not the whole request.
/// </summary>
public sealed record OfflineSyncRecordRequest(
    string? ClientRecordId,
    string? Type,
    DateTimeOffset? CapturedAtUtc,
    int? LocalVersion,
    long? ItemId,
    decimal? Latitude,
    decimal? Longitude,
    string? NoteText = null,
    string? PhotoRef = null);

public sealed record ReportDeviationRequest(
    Guid EventId,
    DateTimeOffset ObservedAtUtc,
    long TargetItemId);