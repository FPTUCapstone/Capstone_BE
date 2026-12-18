using TripMate.Domain.Entities;

namespace TripMate.Application.Features.OfflineSync.Common;

/// <summary>The record kinds synchronized by UC-70 (GPS, navigation state, trip notes, and trip photos).</summary>
public static class OfflineSyncRecordTypes
{
    public const string GpsPoint = OfflineSyncItem.GpsPointRecordType;
    public const string ItemReached = OfflineSyncItem.ItemReachedRecordType;
    public const string ItemSkipped = OfflineSyncItem.ItemSkippedRecordType;
    public const string Departed = OfflineSyncItem.DepartedRecordType;
    public const string Finished = OfflineSyncItem.FinishedRecordType;
    public const string Note = OfflineSyncItem.NoteRecordType;
    public const string Photo = OfflineSyncItem.PhotoRecordType;

    public static readonly IReadOnlyList<string> Supported =
    [
        GpsPoint,
        ItemReached,
        ItemSkipped,
        Departed,
        Finished,
        Note,
        Photo,
    ];
}