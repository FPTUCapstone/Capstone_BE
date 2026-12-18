using System.Text.Json;

using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>
/// The server-side view of one client record, without coordinates. The payload built from it can never carry a
/// location: GPS samples live only in trip.TripLocationLogs.
/// </summary>
public sealed record OfflineSyncItemData(
    string ClientRecordId,
    string RecordType,
    DateTimeOffset CapturedAtUtc,
    int? LocalVersion,
    long? ItemId,
    DateTimeOffset? EffectiveAtUtc,
    string? NoteText = null,
    string? PhotoRef = null);

/// <summary>
/// A staged client record in trip.OfflineSyncItems (UC-70). Its outcome is stored so that a retried record is
/// answered from the row instead of being evaluated again.
/// </summary>
public sealed class OfflineSyncItem : BaseEntity
{
    public const string GpsPointRecordType = "GpsPoint";
    public const string ItemReachedRecordType = "ItemReached";
    public const string ItemSkippedRecordType = "ItemSkipped";
    public const string DepartedRecordType = "Departed";
    public const string FinishedRecordType = "Finished";
    public const string NoteRecordType = "Note";
    public const string PhotoRecordType = "Photo";

    public const string GpsLogDataType = "GpsLog";
    public const string TripStateChangeDataType = "TripStateChange";
    public const string OtherDataType = "Other";

    public const string AppliedOutcome = "Applied";
    public const string ReplayedOutcome = "Replayed";
    public const string ConflictOutcome = "Conflict";
    public const string RejectedOutcome = "Rejected";

    public const string AppliedSyncStatus = "Applied";
    public const string FailedSyncStatus = "Failed";

    public const int ClientRecordIdMaxLength = 100;
    public const int RecordTypeMaxLength = 30;
    public const int ConflictValueMaxLength = 200;

    private OfflineSyncItem()
    {
    }

    public long BatchId { get; private set; }

    public OfflineSyncBatch Batch { get; private set; } = null!;

    public long? TravelerUserId { get; private set; }

    public string? ClientRecordId { get; private set; }

    public string DataType { get; private set; } = OtherDataType;

    public string? RecordType { get; private set; }

    public string Payload { get; private set; } = "{}";

    public DateTimeOffset? ClientTimestampUtc { get; private set; }

    public string SyncStatus { get; private set; } = AppliedSyncStatus;

    public string? Outcome { get; private set; }

    public string? ErrorMessage { get; private set; }

    public int? LocalVersion { get; private set; }

    public string? ConflictField { get; private set; }

    public string? LocalValue { get; private set; }

    public string? ServerValue { get; private set; }

    public string? AppliedValue { get; private set; }

    public DateTimeOffset? ResolvedAtUtc { get; private set; }

    public DateTimeOffset? AcknowledgedAtUtc { get; private set; }

    public DateTimeOffset? SyncedAtUtc { get; private set; }

    public bool IsConflict => Outcome == ConflictOutcome;

    public static OfflineSyncItem Applied(OfflineSyncBatch batch, OfflineSyncItemData data, DateTimeOffset nowUtc) =>
        Stage(batch, data, AppliedOutcome, AppliedSyncStatus, nowUtc);

    public static OfflineSyncItem Replayed(OfflineSyncBatch batch, OfflineSyncItemData data, DateTimeOffset nowUtc) =>
        Stage(batch, data, ReplayedOutcome, AppliedSyncStatus, nowUtc);

    public static OfflineSyncItem Conflict(
        OfflineSyncBatch batch,
        OfflineSyncItemData data,
        string conflictField,
        string localValue,
        string serverValue,
        string appliedValue,
        DateTimeOffset nowUtc)
    {
        var item = Stage(batch, data, ConflictOutcome, AppliedSyncStatus, nowUtc);
        item.ConflictField = Required(conflictField, RecordTypeMaxLength, nameof(conflictField));
        item.LocalValue = Required(localValue, ConflictValueMaxLength, nameof(localValue));
        item.ServerValue = Required(serverValue, ConflictValueMaxLength, nameof(serverValue));
        item.AppliedValue = Required(appliedValue, ConflictValueMaxLength, nameof(appliedValue));
        item.ResolvedAtUtc = nowUtc;
        return item;
    }

    public static OfflineSyncItem Rejected(
        OfflineSyncBatch batch,
        OfflineSyncItemData data,
        string reasonCode,
        DateTimeOffset nowUtc)
    {
        var item = Stage(batch, data, RejectedOutcome, FailedSyncStatus, nowUtc);
        item.ErrorMessage = Required(reasonCode, 1000, nameof(reasonCode));
        return item;
    }

    /// <summary>Stamps the Traveler review of a conflict; the first time is kept. False for a row that is not a conflict.</summary>
    public bool Acknowledge(DateTimeOffset nowUtc)
    {
        if (!IsConflict)
        {
            return false;
        }

        if (nowUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The acknowledgement time must be UTC.", nameof(nowUtc));
        }

        AcknowledgedAtUtc ??= nowUtc;
        return true;
    }

    private static OfflineSyncItem Stage(
        OfflineSyncBatch batch,
        OfflineSyncItemData data,
        string outcome,
        string syncStatus,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(data);
        if (nowUtc.Offset != TimeSpan.Zero || data.CapturedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("Every timestamp must be UTC.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(data.ClientRecordId);
        if (data.ClientRecordId.Length > ClientRecordIdMaxLength)
        {
            throw new ArgumentException(
                $"A client record id cannot exceed {ClientRecordIdMaxLength} characters.",
                nameof(data));
        }

        var recordType = string.IsNullOrWhiteSpace(data.RecordType) ? "Unknown" : data.RecordType.Trim();
        if (recordType.Length > RecordTypeMaxLength)
        {
            recordType = recordType[..RecordTypeMaxLength];
        }

        var item = new OfflineSyncItem
        {
            Batch = batch,
            TravelerUserId = batch.TravelerUserId,
            ClientRecordId = data.ClientRecordId,
            DataType = DataTypeFor(recordType),
            RecordType = recordType,
            Payload = BuildPayload(recordType, data),
            ClientTimestampUtc = data.CapturedAtUtc,
            Outcome = outcome,
            SyncStatus = syncStatus,
            LocalVersion = data.LocalVersion,
            SyncedAtUtc = nowUtc,
        };
        batch.Attach(item);
        return item;
    }

    private static string DataTypeFor(string recordType) => recordType switch
    {
        GpsPointRecordType => GpsLogDataType,
        ItemReachedRecordType or ItemSkippedRecordType or DepartedRecordType or FinishedRecordType => TripStateChangeDataType,
        _ => OtherDataType,
    };

    private static string BuildPayload(string recordType, OfflineSyncItemData data)
    {
        var fields = new Dictionary<string, object> { ["type"] = recordType };
        if (data.ItemId is { } itemId)
        {
            fields["itemId"] = itemId;
        }

        if (data.LocalVersion is { } localVersion)
        {
            fields["localVersion"] = localVersion;
        }

        if (data.EffectiveAtUtc is { } effectiveAtUtc)
        {
            fields["effectiveAtUtc"] = effectiveAtUtc.UtcDateTime.ToString("O");
        }

        if (!string.IsNullOrWhiteSpace(data.NoteText))
        {
            fields["noteText"] = data.NoteText.Trim();
        }

        if (!string.IsNullOrWhiteSpace(data.PhotoRef))
        {
            fields["photoRef"] = data.PhotoRef.Trim();
        }

        return JsonSerializer.Serialize(fields);
    }

    private static string Required(string value, int maxLength, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value.Length > maxLength ? value[..maxLength] : value;
    }
}