namespace TripMate.Domain.Entities;

/// <summary>
/// A synchronized position sample in trip.TripLocationLogs. Read by UC-59; written by the UC-70 offline
/// synchronization through <see cref="Create"/>.
/// </summary>
public sealed class TripLocationLog
{
    private TripLocationLog()
    {
    }

    public static TripLocationLog Create(
        TripSession session,
        decimal latitude,
        decimal longitude,
        DateTimeOffset recordedAtUtc,
        DateTimeOffset syncedAtUtc,
        bool isOfflineCaptured)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (latitude is < -90 or > 90)
        {
            throw new ArgumentOutOfRangeException(nameof(latitude));
        }

        if (longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(longitude));
        }

        if (recordedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The recorded time must be UTC.", nameof(recordedAtUtc));
        }

        if (syncedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The synchronization time must be UTC.", nameof(syncedAtUtc));
        }

        return new TripLocationLog
        {
            Session = session,
            Latitude = latitude,
            Longitude = longitude,
            RecordedAtUtc = recordedAtUtc,
            SyncedAtUtc = syncedAtUtc,
            IsOfflineCaptured = isOfflineCaptured,
        };
    }

    public long Id { get; private set; }

    public long SessionId { get; private set; }

    public TripSession Session { get; private set; } = null!;

    public decimal Latitude { get; private set; }

    public decimal Longitude { get; private set; }

    public DateTimeOffset RecordedAtUtc { get; private set; }

    public DateTimeOffset? SyncedAtUtc { get; private set; }

    public bool IsOfflineCaptured { get; private set; }
}