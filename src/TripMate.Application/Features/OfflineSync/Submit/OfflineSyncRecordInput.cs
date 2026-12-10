namespace TripMate.Application.Features.OfflineSync.Submit;

/// <summary>
/// One record as the client sent it, before validation. Every field is nullable on purpose: a missing field is a
/// per-record <c>incomplete_record</c> (BR-38), never a failure of the whole batch.
/// </summary>
public sealed record OfflineSyncRecordInput(
    string? ClientRecordId,
    string? Type,
    DateTimeOffset? CapturedAtUtc,
    int? LocalVersion,
    long? ItemId,
    decimal? Latitude,
    decimal? Longitude,
    string? NoteText = null,
    string? PhotoRef = null);