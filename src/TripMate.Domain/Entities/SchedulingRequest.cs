using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

public class SchedulingRequest : BaseEntity
{
    public const int RequestHashLength = 64;
    public const int TimeZoneIdMaxLength = 100;
    public const int StartLocationNameMaxLength = 200;

    /// <summary>Shortest trip a Traveler can request: one hour.</summary>
    public const int MinAvailableMinutes = 60;

    /// <summary>Longest new trip a Traveler can request: a single day of at most 16 hours.</summary>
    public const int MaxNewTripMinutes = 16 * 60;

    /// <summary>
    /// Longest stored trip. Trips of up to 72 hours were accepted before the single-day rule, so editing,
    /// regenerating and rerouting them keep working.
    /// </summary>
    public const int MaxAvailableMinutes = 72 * 60;

    /// <summary>Smallest "explore around" radius, in kilometres.</summary>
    public const int MinSearchRadiusKm = 1;

    /// <summary>Largest "explore around" radius, in kilometres (e.g. Da Nang to Hue is about 85 km).</summary>
    public const int MaxSearchRadiusKm = 100;

    private SchedulingRequest()
    {
    }

    public long TravelerUserId { get; private set; }

    public User TravelerUser { get; private set; } = null!;

    public Guid IdempotencyKey { get; private set; }

    public string RequestHash { get; private set; } = string.Empty;

    public DateTimeOffset StartAtUtc { get; private set; }

    public string TimeZoneId { get; private set; } = string.Empty;

    public decimal StartLatitude { get; private set; }

    public decimal StartLongitude { get; private set; }

    public string? StartLocationName { get; private set; }

    public decimal ExplorationLatitude { get; private set; }

    public decimal ExplorationLongitude { get; private set; }

    public long? EndPointOfInterestId { get; private set; }

    public bool ReturnToStart { get; private set; }

    public int AvailableMinutes { get; private set; }

    public TransportMode TransportMode { get; private set; }

    public decimal SearchRadiusKm { get; private set; }

    public decimal? BudgetVnd { get; private set; }

    public string MandatoryPoiIdsJson { get; private set; } = "[]";

    public RestPreference RestPreference { get; private set; }

    /// <summary>The Traveler accepts shorter visits so that the chosen places fit.</summary>
    public bool AllowShorterVisits { get; private set; }

    /// <summary>The Traveler wants a lunch break in the plan.</summary>
    public bool LunchBreak { get; private set; }

    /// <summary>Places the system added to fill spare time and the Traveler removed; never added again.</summary>
    public string? FillDismissedPoiIdsJson { get; private set; }

    /// <summary>
    /// The Traveler answered the spare-time prompt (added places or said no), so it is not shown again on any device
    /// until an edit frees time or the draft is regenerated.
    /// </summary>
    public bool FillPromptClosed { get; private set; }

    /// <summary>The trip this request plans a day of; null for a single-day itinerary.</summary>
    public long? TripId { get; private set; }

    public int? DayNo { get; private set; }

    public Trip? Trip { get; private set; }

    public SchedulingRequestStatus Status { get; private set; }

    public DateTimeOffset RequestedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public string? FailureCode { get; private set; }

    public string? FailureMessage { get; private set; }

    public Guid? GenerationOwnerId { get; private set; }

    public DateTimeOffset? GenerationLeaseExpiresAtUtc { get; private set; }

    public int GenerationAttempt { get; private set; }

    public static SchedulingRequest Create(
        long travelerUserId,
        Guid operationKey,
        string requestHash,
        DateTimeOffset startAtUtc,
        string timeZoneId,
        decimal startLatitude,
        decimal startLongitude,
        decimal explorationLatitude,
        decimal explorationLongitude,
        long? endPointOfInterestId,
        bool returnToStart,
        int availableMinutes,
        TransportMode transportMode,
        decimal searchRadiusKm,
        decimal? budgetVnd,
        string mandatoryPoiIdsJson,
        RestPreference restPreference,
        DateTimeOffset requestedAtUtc,
        string? startLocationName = null,
        bool allowShorterVisits = false,
        bool lunchBreak = false)
    {
        if (travelerUserId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(travelerUserId));
        }

        if (operationKey == Guid.Empty)
        {
            throw new ArgumentException("An idempotency key is required.", nameof(operationKey));
        }

        var normalizedHash = NormalizeRequestHash(requestHash);
        var normalizedTimeZoneId = NormalizeTimeZoneId(timeZoneId);

        if (!Enum.IsDefined(restPreference))
        {
            throw new ArgumentOutOfRangeException(nameof(restPreference));
        }

        ValidateCoordinate(startLatitude, -90m, 90m, nameof(startLatitude));
        ValidateCoordinate(startLongitude, -180m, 180m, nameof(startLongitude));
        ValidateCoordinate(explorationLatitude, -90m, 90m, nameof(explorationLatitude));
        ValidateCoordinate(explorationLongitude, -180m, 180m, nameof(explorationLongitude));
        if (endPointOfInterestId is <= 0 || endPointOfInterestId.HasValue == returnToStart)
        {
            throw new ArgumentException(
                "Exactly one end point option must be selected.",
                nameof(endPointOfInterestId));
        }

        if (availableMinutes is < MinAvailableMinutes or > MaxNewTripMinutes)
        {
            throw new ArgumentOutOfRangeException(nameof(availableMinutes));
        }

        if (!Enum.IsDefined(transportMode))
        {
            throw new ArgumentOutOfRangeException(nameof(transportMode));
        }

        if (searchRadiusKm is < MinSearchRadiusKm or > MaxSearchRadiusKm)
        {
            throw new ArgumentOutOfRangeException(nameof(searchRadiusKm));
        }

        if (budgetVnd is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(budgetVnd));
        }

        if (string.IsNullOrWhiteSpace(mandatoryPoiIdsJson))
        {
            throw new ArgumentException("Mandatory POI IDs are required.", nameof(mandatoryPoiIdsJson));
        }

        var normalizedStartLocationName = NormalizeOptionalStartLocationName(startLocationName);

        return new SchedulingRequest
        {
            TravelerUserId = travelerUserId,
            IdempotencyKey = operationKey,
            RequestHash = normalizedHash,
            StartAtUtc = startAtUtc,
            TimeZoneId = normalizedTimeZoneId,
            StartLatitude = NormalizeCoordinate(startLatitude),
            StartLongitude = NormalizeCoordinate(startLongitude),
            StartLocationName = normalizedStartLocationName,
            ExplorationLatitude = NormalizeCoordinate(explorationLatitude),
            ExplorationLongitude = NormalizeCoordinate(explorationLongitude),
            EndPointOfInterestId = endPointOfInterestId,
            ReturnToStart = returnToStart,
            AvailableMinutes = availableMinutes,
            TransportMode = transportMode,
            SearchRadiusKm = NormalizeDecimal(searchRadiusKm, 2),
            BudgetVnd = budgetVnd is decimal budget ? NormalizeDecimal(budget, 2) : null,
            MandatoryPoiIdsJson = mandatoryPoiIdsJson,
            RestPreference = restPreference,
            AllowShorterVisits = allowShorterVisits,
            LunchBreak = lunchBreak,
            Status = SchedulingRequestStatus.Pending,
            RequestedAtUtc = requestedAtUtc,
        };
    }

    public void AssignToTripDay(Trip trip, int dayNo)
    {
        ArgumentNullException.ThrowIfNull(trip);
        if (trip.TravelerUserId != TravelerUserId)
        {
            throw new InvalidOperationException("A trip day belongs to the traveler of the trip.");
        }

        if (dayNo < 1 || dayNo > trip.DayCount)
        {
            throw new ArgumentOutOfRangeException(nameof(dayNo));
        }

        Trip = trip;
        TripId = trip.Id > 0 ? trip.Id : null;
        DayNo = dayNo;
    }

    private void MarkCompleted(DateTimeOffset completedAtUtc)
    {
        Status = SchedulingRequestStatus.Completed;
        CompletedAtUtc = completedAtUtc.ToUniversalTime();
        FailureCode = null;
        FailureMessage = null;
    }

    private void MarkFailed(
        string failureCode,
        string failureMessage,
        DateTimeOffset completedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(failureCode))
        {
            throw new ArgumentException("A failure code is required.", nameof(failureCode));
        }

        var normalizedFailureMessage = string.IsNullOrWhiteSpace(failureMessage)
            ? throw new ArgumentException("A failure message is required.", nameof(failureMessage))
            : failureMessage.Trim();

        Status = SchedulingRequestStatus.Failed;
        FailureCode = failureCode.Trim();
        FailureMessage = normalizedFailureMessage;
        CompletedAtUtc = completedAtUtc.ToUniversalTime();
    }

    public void ClaimGeneration(
        Guid ownerId,
        DateTimeOffset leaseExpiresAtUtc,
        DateTimeOffset claimedAtUtc)
    {
        ValidateOwner(ownerId);
        var claimedAt = claimedAtUtc.ToUniversalTime();
        var leaseExpiresAt = leaseExpiresAtUtc.ToUniversalTime();
        if (leaseExpiresAt <= claimedAt)
        {
            throw new ArgumentException(
                "The generation lease must expire after it is claimed.",
                nameof(leaseExpiresAtUtc));
        }

        var canClaim = Status == SchedulingRequestStatus.Pending
            || (Status == SchedulingRequestStatus.Processing
                && GenerationLeaseExpiresAtUtc.HasValue
                && GenerationLeaseExpiresAtUtc.Value <= claimedAt);
        if (!canClaim)
        {
            throw new InvalidOperationException(
                "The scheduling request is not available for generation.");
        }

        var nextAttempt = checked(GenerationAttempt + 1);
        Status = SchedulingRequestStatus.Processing;
        GenerationOwnerId = ownerId;
        GenerationLeaseExpiresAtUtc = leaseExpiresAt;
        GenerationAttempt = nextAttempt;
    }

    public void RenewGenerationLease(
        Guid ownerId,
        DateTimeOffset leaseExpiresAtUtc,
        DateTimeOffset renewedAtUtc)
    {
        var renewedAt = renewedAtUtc.ToUniversalTime();
        EnsureActiveOwner(ownerId, renewedAt);
        var leaseExpiresAt = leaseExpiresAtUtc.ToUniversalTime();
        if (leaseExpiresAt <= renewedAt)
        {
            throw new ArgumentException(
                "The renewed generation lease must expire in the future.",
                nameof(leaseExpiresAtUtc));
        }

        GenerationLeaseExpiresAtUtc = leaseExpiresAt;
    }

    /// <summary>
    /// Drops mandatory places that are not in <paramref name="keptPoiIds"/> any more (the traveler removed or
    /// replaced them). The mandatory list never grows here.
    /// </summary>
    public void KeepOnlyMandatoryPois(IEnumerable<long> keptPoiIds)
    {
        ArgumentNullException.ThrowIfNull(keptPoiIds);
        var kept = keptPoiIds.ToHashSet();
        var current = System.Text.Json.JsonSerializer.Deserialize<long[]>(MandatoryPoiIdsJson) ?? [];
        var remaining = current.Where(kept.Contains).ToArray();
        if (remaining.Length != current.Length)
        {
            MandatoryPoiIdsJson = System.Text.Json.JsonSerializer.Serialize(remaining);
        }
    }

    public IReadOnlyCollection<long> FillDismissedPoiIds() =>
        string.IsNullOrWhiteSpace(FillDismissedPoiIdsJson)
            ? []
            : System.Text.Json.JsonSerializer.Deserialize<long[]>(FillDismissedPoiIdsJson) ?? [];

    /// <summary>Remembers added places the Traveler removed, so that filling spare time skips them.</summary>
    public void DismissFillPois(IEnumerable<long> poiIds)
    {
        ArgumentNullException.ThrowIfNull(poiIds);
        var current = FillDismissedPoiIds();
        var merged = current.Concat(poiIds).Distinct().Order().ToArray();
        if (merged.Length != current.Count)
        {
            FillDismissedPoiIdsJson = System.Text.Json.JsonSerializer.Serialize(merged);
        }
    }

    public void CloseFillPrompt() => FillPromptClosed = true;

    public void ReopenFillPrompt() => FillPromptClosed = false;

    public void CompleteGeneration(Guid ownerId, DateTimeOffset completedAtUtc)
    {
        var completedAt = completedAtUtc.ToUniversalTime();
        EnsureActiveOwner(ownerId, completedAt);
        MarkCompleted(completedAt);
        ClearGenerationLease();
    }

    public void FailGeneration(
        Guid ownerId,
        string failureCode,
        string failureMessage,
        DateTimeOffset completedAtUtc)
    {
        var completedAt = completedAtUtc.ToUniversalTime();
        EnsureActiveOwner(ownerId, completedAt);
        MarkFailed(failureCode, failureMessage, completedAt);
        ClearGenerationLease();
    }

    public void ReleaseGeneration(Guid ownerId, DateTimeOffset releasedAtUtc)
    {
        EnsureActiveOwner(ownerId, releasedAtUtc.ToUniversalTime());
        Status = SchedulingRequestStatus.Pending;
        CompletedAtUtc = null;
        FailureCode = null;
        FailureMessage = null;
        ClearGenerationLease();
    }

    private void EnsureActiveOwner(Guid ownerId, DateTimeOffset observedAtUtc)
    {
        EnsureCurrentOwner(ownerId);
        if (!GenerationLeaseExpiresAtUtc.HasValue
            || GenerationLeaseExpiresAtUtc.Value <= observedAtUtc.ToUniversalTime())
        {
            throw new InvalidOperationException("The generation lease has expired.");
        }
    }

    private void EnsureCurrentOwner(Guid ownerId)
    {
        ValidateOwner(ownerId);
        if (Status != SchedulingRequestStatus.Processing || GenerationOwnerId != ownerId)
        {
            throw new InvalidOperationException(
                "The caller does not own the active generation lease.");
        }
    }

    private static void ValidateOwner(Guid ownerId)
    {
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("A generation owner is required.", nameof(ownerId));
        }
    }

    private void ClearGenerationLease()
    {
        GenerationOwnerId = null;
        GenerationLeaseExpiresAtUtc = null;
    }

    private static string NormalizeRequestHash(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length != RequestHashLength)
        {
            throw new ArgumentException(
                $"A request hash must contain exactly {RequestHashLength} characters.",
                nameof(value));
        }

        return value;
    }

    private static string NormalizeTimeZoneId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A time zone is required.", nameof(value));
        }

        var normalized = value.Trim();
        if (normalized.Length > TimeZoneIdMaxLength)
        {
            throw new ArgumentException(
                $"A time zone cannot exceed {TimeZoneIdMaxLength} characters.",
                nameof(value));
        }

        return normalized;
    }

    private static void ValidateCoordinate(decimal value, decimal minimum, decimal maximum, string parameterName)
    {
        if (value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(parameterName);
        }
    }

    private static string? NormalizeOptionalStartLocationName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > StartLocationNameMaxLength)
        {
            throw new ArgumentException(
                $"A start location name cannot exceed {StartLocationNameMaxLength} characters.",
                nameof(value));
        }

        return normalized;
    }

    private static decimal NormalizeCoordinate(decimal value) =>
        NormalizeDecimal(value, 6);

    private static decimal NormalizeDecimal(decimal value, int decimals) =>
        Math.Round(value, decimals, MidpointRounding.AwayFromZero);
}