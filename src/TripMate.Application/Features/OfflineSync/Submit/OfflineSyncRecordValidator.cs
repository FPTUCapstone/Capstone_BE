using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.OfflineSync.Submit;

/// <summary>Checks 1-4 of spec 3.2 for one record. Pure: no I/O, no session state beyond its start time.</summary>
public static class OfflineSyncRecordValidator
{
    /// <summary>
    /// A record can be stored and replayed only with a usable id. An unkeyed record is reported by its array index
    /// and never stored, so a retry cannot create a second row for it.
    /// </summary>
    public static bool IsKeyed(OfflineSyncRecordInput record) =>
        !string.IsNullOrWhiteSpace(record.ClientRecordId)
        && record.ClientRecordId.Length <= OfflineSyncItem.ClientRecordIdMaxLength;

    /// <returns>The reason code of the first failing check, or <c>null</c> when the record may be evaluated.</returns>
    public static string? Validate(
        OfflineSyncRecordInput record,
        DateTimeOffset sessionStartedAtUtc,
        DateTimeOffset nowUtc,
        TimeSpan clockSkewTolerance)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (record.Type is null || !OfflineSyncRecordTypes.Supported.Contains(record.Type))
        {
            return OfflineSyncReasonCodes.UnsupportedRecordType;
        }

        if (!IsComplete(record))
        {
            return OfflineSyncReasonCodes.IncompleteRecord;
        }

        if (record.Type == OfflineSyncRecordTypes.GpsPoint
            && (record.Latitude is < -90 or > 90 || record.Longitude is < -180 or > 180))
        {
            return OfflineSyncReasonCodes.InvalidCoordinates;
        }

        var capturedAtUtc = record.CapturedAtUtc!.Value;
        if (capturedAtUtc > nowUtc + clockSkewTolerance)
        {
            return OfflineSyncReasonCodes.CapturedInFuture;
        }

        return capturedAtUtc < sessionStartedAtUtc - clockSkewTolerance
            ? OfflineSyncReasonCodes.CapturedBeforeSessionStart
            : null;
    }

    private static bool IsComplete(OfflineSyncRecordInput record)
    {
        if (!IsKeyed(record)
            || record.CapturedAtUtc is not { } capturedAtUtc
            || capturedAtUtc.Offset != TimeSpan.Zero
            || record.LocalVersion is < 1)
        {
            return false;
        }

        return record.Type switch
        {
            OfflineSyncRecordTypes.ItemReached or OfflineSyncRecordTypes.ItemSkipped => record.ItemId is > 0,
            OfflineSyncRecordTypes.GpsPoint => record.Latitude is not null && record.Longitude is not null,
            OfflineSyncRecordTypes.Note => !string.IsNullOrWhiteSpace(record.NoteText) && record.NoteText.Trim().Length <= 2000,
            OfflineSyncRecordTypes.Photo => !string.IsNullOrWhiteSpace(record.PhotoRef) && record.PhotoRef.Trim().Length <= 1000,
            _ => true,
        };
    }
}