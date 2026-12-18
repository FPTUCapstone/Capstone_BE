using System.Text.Json;

using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>
/// A trip of 2 to 4 days; every day is its own scheduling request and itinerary. The row is also the generation
/// reservation of the trip: only the owner of an unexpired lease may save it, so one idempotency key never makes two
/// trips.
/// </summary>
public class Trip : BaseEntity
{
    public const int MinDays = 2;
    public const int MaxDays = 4;
    public const int TitleMaxLength = 200;
    public const int FailureMessageMaxLength = 500;

    private Trip()
    {
    }

    public long TravelerUserId { get; private set; }

    public string? Title { get; private set; }

    public DateOnly StartDate { get; private set; }

    public int DayCount { get; private set; }

    /// <summary>"Today" of the trip is read in this zone.</summary>
    public string TimeZoneId { get; private set; } = string.Empty;

    public long? LodgingPoiId { get; private set; }

    /// <summary>The budget of the whole trip.</summary>
    public decimal? BudgetVnd { get; private set; }

    /// <summary>Every place the traveler chose; the ones no day holds are reported as unplaced.</summary>
    public string MandatoryPoiIdsJson { get; private set; } = "[]";

    public Guid IdempotencyKey { get; private set; }

    public string RequestHash { get; private set; } = string.Empty;

    public TripStatus Status { get; private set; }

    public Guid? GenerationOwnerId { get; private set; }

    public DateTimeOffset? GenerationLeaseExpiresAtUtc { get; private set; }

    public int GenerationAttempt { get; private set; }

    public string? FailureCode { get; private set; }

    public string? FailureMessage { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    /// <summary>A new trip, already claimed by <paramref name="ownerId"/> as its first generation attempt.</summary>
    public static Trip Reserve(
        long travelerUserId,
        Guid idempotencyKey,
        string requestHash,
        string? title,
        DateOnly startDate,
        int dayCount,
        string timeZoneId,
        long? lodgingPoiId,
        decimal? budgetVnd,
        IReadOnlyCollection<long> mandatoryPoiIds,
        Guid ownerId,
        DateTimeOffset leaseExpiresAtUtc,
        DateTimeOffset nowUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(travelerUserId);
        ArgumentNullException.ThrowIfNull(mandatoryPoiIds);
        if (idempotencyKey == Guid.Empty)
        {
            throw new ArgumentException("An idempotency key is required.", nameof(idempotencyKey));
        }

        if (requestHash is not { Length: SchedulingRequest.RequestHashLength })
        {
            throw new ArgumentException(
                $"A request hash must contain exactly {SchedulingRequest.RequestHashLength} characters.",
                nameof(requestHash));
        }

        if (dayCount is < MinDays or > MaxDays)
        {
            throw new ArgumentOutOfRangeException(nameof(dayCount));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(timeZoneId);
        var normalizedTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        if (normalizedTitle?.Length > TitleMaxLength)
        {
            throw new ArgumentException($"A title cannot exceed {TitleMaxLength} characters.", nameof(title));
        }

        if (budgetVnd is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(budgetVnd));
        }

        var trip = new Trip
        {
            TravelerUserId = travelerUserId,
            IdempotencyKey = idempotencyKey,
            RequestHash = requestHash,
            Title = normalizedTitle,
            StartDate = startDate,
            DayCount = dayCount,
            TimeZoneId = timeZoneId.Trim(),
            LodgingPoiId = lodgingPoiId,
            BudgetVnd = budgetVnd,
            MandatoryPoiIdsJson = JsonSerializer.Serialize(mandatoryPoiIds),
            Status = TripStatus.Processing,
            CreatedAtUtc = nowUtc.ToUniversalTime(),
        };
        trip.TakeLease(ownerId, leaseExpiresAtUtc, nowUtc);
        return trip;
    }

    /// <summary>
    /// The traveler removed these places from a day, so they are no longer chosen and must not show as unplaced.
    /// </summary>
    public void ForgetChosenPlaces(IEnumerable<long> removedPoiIds)
    {
        ArgumentNullException.ThrowIfNull(removedPoiIds);
        var removed = removedPoiIds.ToHashSet();
        var chosen = JsonSerializer.Deserialize<long[]>(MandatoryPoiIdsJson) ?? [];
        var remaining = chosen.Where(id => !removed.Contains(id)).ToArray();
        if (remaining.Length != chosen.Length)
        {
            MandatoryPoiIdsJson = JsonSerializer.Serialize(remaining);
        }
    }

    /// <summary>Takes over a trip whose owner let the lease expire.</summary>
    public void Claim(Guid ownerId, DateTimeOffset leaseExpiresAtUtc, DateTimeOffset nowUtc)
    {
        if (Status != TripStatus.Processing || GenerationLeaseExpiresAtUtc > nowUtc.ToUniversalTime())
        {
            throw new InvalidOperationException("The trip is not available for generation.");
        }

        TakeLease(ownerId, leaseExpiresAtUtc, nowUtc);
    }

    public void RenewLease(Guid ownerId, DateTimeOffset leaseExpiresAtUtc, DateTimeOffset nowUtc)
    {
        EnsureActiveOwner(ownerId, nowUtc);
        GenerationLeaseExpiresAtUtc = leaseExpiresAtUtc.ToUniversalTime();
    }

    public void Complete(Guid ownerId, DateTimeOffset nowUtc)
    {
        EnsureActiveOwner(ownerId, nowUtc);
        Finish(TripStatus.Completed, nowUtc);
    }

    public void Fail(Guid ownerId, string failureCode, string failureMessage, DateTimeOffset nowUtc)
    {
        EnsureActiveOwner(ownerId, nowUtc);
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(failureMessage);
        var message = failureMessage.Trim();
        FailureCode = failureCode.Trim();
        FailureMessage = message.Length > FailureMessageMaxLength ? message[..FailureMessageMaxLength] : message;
        Finish(TripStatus.Failed, nowUtc);
    }

    /// <summary>Gives the trip up after a retryable failure: the same idempotency key generates it again.</summary>
    public void Abandon(Guid ownerId, DateTimeOffset nowUtc)
    {
        EnsureActiveOwner(ownerId, nowUtc);
        GenerationLeaseExpiresAtUtc = nowUtc.ToUniversalTime();
    }

    private void TakeLease(Guid ownerId, DateTimeOffset leaseExpiresAtUtc, DateTimeOffset nowUtc)
    {
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("A generation owner is required.", nameof(ownerId));
        }

        if (leaseExpiresAtUtc <= nowUtc)
        {
            throw new ArgumentException(
                "The generation lease must expire after it is claimed.",
                nameof(leaseExpiresAtUtc));
        }

        GenerationOwnerId = ownerId;
        GenerationLeaseExpiresAtUtc = leaseExpiresAtUtc.ToUniversalTime();
        GenerationAttempt = checked(GenerationAttempt + 1);
    }

    private void EnsureActiveOwner(Guid ownerId, DateTimeOffset nowUtc)
    {
        if (Status != TripStatus.Processing
            || GenerationOwnerId != ownerId
            || GenerationLeaseExpiresAtUtc <= nowUtc.ToUniversalTime())
        {
            throw new InvalidOperationException("The caller does not own the active generation lease.");
        }
    }

    private void Finish(TripStatus status, DateTimeOffset nowUtc)
    {
        Status = status;
        CompletedAtUtc = nowUtc.ToUniversalTime();
        GenerationOwnerId = null;
        GenerationLeaseExpiresAtUtc = null;
    }
}