using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>
/// Persistent outbox work item requesting semantic search vector synchronization
/// (upsert or deletion based on authoritative SQL visibility) for a tour.
/// </summary>
public sealed class TourSearchIndexOutboxItem : BaseEntity
{
    public const int StatusMaxLength = 16;
    public const int LastErrorCodeMaxLength = 100;
    public const int DefaultMaxAttempts = 8;
    public const int MaximumAllowedAttempts = 100;

    private TourSearchIndexOutboxItem()
    {
    }

    public long TourId { get; private set; }

    public TourSearchIndexSyncStatus Status { get; private set; }

    public DateTimeOffset NotBeforeAtUtc { get; private set; }

    public int AttemptCount { get; private set; }

    public int MaxAttempts { get; private set; }

    public Guid? LeaseToken { get; private set; }

    public DateTimeOffset? LeaseExpiresAtUtc { get; private set; }

    public string? LastErrorCode { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public static TourSearchIndexOutboxItem Create(
        long tourId,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? notBeforeAtUtc = null,
        int maxAttempts = DefaultMaxAttempts)
    {
        if (tourId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tourId), "A positive tour id is required.");
        }

        if (maxAttempts is < 1 or > MaximumAllowedAttempts)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        }

        var createdAt = createdAtUtc.ToUniversalTime();
        var notBefore = (notBeforeAtUtc ?? createdAt).ToUniversalTime();
        if (notBefore < createdAt)
        {
            throw new ArgumentOutOfRangeException(nameof(notBeforeAtUtc));
        }

        return new TourSearchIndexOutboxItem
        {
            TourId = tourId,
            Status = TourSearchIndexSyncStatus.Pending,
            NotBeforeAtUtc = notBefore,
            AttemptCount = 0,
            MaxAttempts = maxAttempts,
            CreatedAtUtc = createdAt,
            UpdatedAtUtc = createdAt,
        };
    }

    public void BeginAttempt(
        Guid leaseToken,
        DateTimeOffset leaseExpiresAtUtc,
        DateTimeOffset startedAtUtc)
    {
        EnsureStatus(TourSearchIndexSyncStatus.Pending);
        if (leaseToken == Guid.Empty)
        {
            throw new ArgumentException("A lease token is required.", nameof(leaseToken));
        }

        var startedAt = startedAtUtc.ToUniversalTime();
        var leaseExpiresAt = leaseExpiresAtUtc.ToUniversalTime();
        if (startedAt < NotBeforeAtUtc)
        {
            throw new InvalidOperationException("Sync item is not due yet.");
        }

        if (AttemptCount >= MaxAttempts)
        {
            throw new InvalidOperationException("Sync item has no attempts remaining.");
        }

        if (leaseExpiresAt <= startedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseExpiresAtUtc));
        }

        Status = TourSearchIndexSyncStatus.InProgress;
        AttemptCount++;
        LeaseToken = leaseToken;
        LeaseExpiresAtUtc = leaseExpiresAt;
        UpdatedAtUtc = startedAt;
    }

    public void ScheduleRetry(
        string errorCode,
        DateTimeOffset notBeforeAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        EnsureStatus(TourSearchIndexSyncStatus.InProgress);
        if (AttemptCount >= MaxAttempts)
        {
            throw new InvalidOperationException("Sync item must be exhausted after its final attempt.");
        }

        var updatedAt = updatedAtUtc.ToUniversalTime();
        var notBefore = notBeforeAtUtc.ToUniversalTime();
        if (notBefore <= updatedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(notBeforeAtUtc));
        }

        Status = TourSearchIndexSyncStatus.Pending;
        NotBeforeAtUtc = notBefore;
        LastErrorCode = NormalizeErrorCode(errorCode);
        LeaseToken = null;
        LeaseExpiresAtUtc = null;
        UpdatedAtUtc = updatedAt;
    }

    public bool RecoverExpiredLease(DateTimeOffset recoveredAtUtc)
    {
        EnsureStatus(TourSearchIndexSyncStatus.InProgress);
        var recoveredAt = recoveredAtUtc.ToUniversalTime();
        if (LeaseExpiresAtUtc is null || LeaseExpiresAtUtc > recoveredAt)
        {
            throw new InvalidOperationException("The sync lease has not expired.");
        }

        if (AttemptCount >= MaxAttempts)
        {
            Exhaust("TOUR_SEARCH_SYNC_LEASE_EXPIRED", recoveredAt);
            return false;
        }

        Status = TourSearchIndexSyncStatus.Pending;
        NotBeforeAtUtc = recoveredAt;
        LeaseToken = null;
        LeaseExpiresAtUtc = null;
        UpdatedAtUtc = recoveredAt;
        return true;
    }

    public void Complete(DateTimeOffset completedAtUtc)
    {
        EnsureStatus(TourSearchIndexSyncStatus.InProgress);
        var completedAt = completedAtUtc.ToUniversalTime();
        Status = TourSearchIndexSyncStatus.Completed;
        LeaseToken = null;
        LeaseExpiresAtUtc = null;
        CompletedAtUtc = completedAt;
        UpdatedAtUtc = completedAt;
    }

    public void Exhaust(string errorCode, DateTimeOffset completedAtUtc)
    {
        EnsureStatus(TourSearchIndexSyncStatus.InProgress);
        if (AttemptCount is < 1 || AttemptCount > MaxAttempts)
        {
            throw new InvalidOperationException("Sync attempt count is outside its configured bounds.");
        }

        var completedAt = completedAtUtc.ToUniversalTime();
        Status = TourSearchIndexSyncStatus.Exhausted;
        LastErrorCode = NormalizeErrorCode(errorCode);
        LeaseToken = null;
        LeaseExpiresAtUtc = null;
        CompletedAtUtc = completedAt;
        UpdatedAtUtc = completedAt;
    }

    private void EnsureStatus(TourSearchIndexSyncStatus expected)
    {
        if (Status != expected)
        {
            throw new InvalidOperationException(
                $"Sync item must be {expected} before this transition.");
        }
    }

    private static string NormalizeErrorCode(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A safe error code is required.", nameof(value));
        }

        var normalized = value.Trim();
        if (normalized.Length > LastErrorCodeMaxLength)
        {
            throw new ArgumentException(
                $"The error code cannot exceed {LastErrorCodeMaxLength} characters.",
                nameof(value));
        }

        return normalized;
    }
}