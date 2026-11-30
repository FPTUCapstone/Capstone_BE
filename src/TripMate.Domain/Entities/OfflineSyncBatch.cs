using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>
/// One upload request of the UC-70 offline synchronization, stored in trip.OfflineSyncBatches. The counters are
/// always recomputed from the batch rows by <see cref="Recalculate"/>, never incremented, so a retried batch
/// cannot be counted twice.
/// </summary>
public sealed class OfflineSyncBatch : BaseEntity
{
    public const string PendingStatus = "Pending";
    public const string CompletedStatus = "Completed";
    public const int DeviceIdMaxLength = 150;

    private readonly List<OfflineSyncItem> _items = [];

    private OfflineSyncBatch()
    {
    }

    public long TravelerUserId { get; private set; }

    public long? SessionId { get; private set; }

    public TripSession? Session { get; private set; }

    public string DeviceId { get; private set; } = string.Empty;

    public Guid BatchId { get; private set; }

    public int TotalItems { get; private set; }

    public int SuccessItems { get; private set; }

    public int FailedItems { get; private set; }

    public string Status { get; private set; } = PendingStatus;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? SyncedAtUtc { get; private set; }

    public IReadOnlyCollection<OfflineSyncItem> Items => _items.AsReadOnly();

    public static OfflineSyncBatch Create(
        TripSession session,
        long travelerUserId,
        Guid batchId,
        string deviceId,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(travelerUserId);
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("A batch id is required.", nameof(batchId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        var device = deviceId.Trim();
        if (device.Length > DeviceIdMaxLength)
        {
            throw new ArgumentException($"A device id cannot exceed {DeviceIdMaxLength} characters.", nameof(deviceId));
        }

        if (nowUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The creation time must be UTC.", nameof(nowUtc));
        }

        return new OfflineSyncBatch
        {
            Session = session,
            TravelerUserId = travelerUserId,
            BatchId = batchId,
            DeviceId = device,
            CreatedAtUtc = nowUtc,
        };
    }

    /// <summary>Sets the counters from the rows the batch holds and closes it. Safe to call any number of times.</summary>
    public void Recalculate(DateTimeOffset nowUtc)
    {
        if (nowUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The synchronization time must be UTC.", nameof(nowUtc));
        }

        TotalItems = _items.Count;
        FailedItems = _items.Count(item => item.Outcome == OfflineSyncItem.RejectedOutcome);
        SuccessItems = TotalItems - FailedItems;
        Status = CompletedStatus;
        SyncedAtUtc = nowUtc;
    }

    internal void Attach(OfflineSyncItem item) => _items.Add(item);
}