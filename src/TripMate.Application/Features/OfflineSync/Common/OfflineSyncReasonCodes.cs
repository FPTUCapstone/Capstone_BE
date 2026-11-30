namespace TripMate.Application.Features.OfflineSync.Common;

/// <summary>Per-record rejection reasons (spec 3.2). Stored as the only text of a rejected inbox row.</summary>
public static class OfflineSyncReasonCodes
{
    public const string UnsupportedRecordType = "unsupported_record_type";
    public const string IncompleteRecord = "incomplete_record";
    public const string InvalidCoordinates = "invalid_coordinates";
    public const string CapturedInFuture = "captured_in_future";
    public const string CapturedBeforeSessionStart = "captured_before_session_start";
    public const string CapturedAfterSessionEnd = "captured_after_session_end";
    public const string SessionInterrupted = "session_interrupted";
    public const string SessionCompleted = "session_completed";
    public const string ItemNotInSnapshot = "item_not_in_snapshot";
    public const string ClientRecordIdReused = "client_record_id_reused";
}