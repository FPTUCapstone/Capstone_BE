using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

public sealed class TripSession : BaseEntity
{
    public const string PlanningState = "Planning";
    public const string NavigatingState = "Navigating";
    public const string ExploringState = "Exploring";
    public const string InterruptedState = "Interrupted";
    public const string CompletedState = "Completed";
    public const string RouteFinishedReason = "RouteFinished";
    public const string TravelerStoppedReason = "TravelerStopped";
    public const string ExpiredReason = "Expired";
    public const string GroupAccessRevokedReason = "GroupAccessRevoked";

    private readonly List<TripSessionItem> _items = [];
    private readonly List<TripStateHistory> _stateHistory = [];

    private TripSession()
    {
    }

    public long ItineraryId { get; private set; }
    public Itinerary Itinerary { get; private set; } = null!;
    public long RequestedItineraryId { get; private set; }
    public long TravelerUserId { get; private set; }
    public User TravelerUser { get; private set; } = null!;
    public Guid StartIdempotencyKey { get; private set; }
    public string FsmState { get; private set; } = PlanningState;
    public string? CompletionReason { get; private set; }
    public long? ExploringItemId { get; private set; }
    public decimal? CurrentLatitude { get; private set; }
    public decimal? CurrentLongitude { get; private set; }
    public DateTimeOffset? StartedAtUtc { get; private set; }
    public DateTimeOffset? ExpiresAtUtc { get; private set; }
    public DateTimeOffset? EndedAtUtc { get; private set; }
    public DateTimeOffset? LastSyncedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public IReadOnlyCollection<TripSessionItem> Items => _items.AsReadOnly();
    public IReadOnlyCollection<TripStateHistory> StateHistory => _stateHistory.AsReadOnly();

    private bool IsTerminal => FsmState is CompletedState or InterruptedState;

    private bool HasReachedEveryItem =>
        _items.All(item => item.Status == TripSessionItem.ReachedStatus);

    public static TripSession Start(
        long itineraryId,
        long requestedItineraryId,
        long travelerUserId,
        Guid startIdempotencyKey,
        DateTimeOffset startedAtUtc,
        DateTimeOffset expiresAtUtc,
        IEnumerable<TripSessionItem> items)
    {
        if (itineraryId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(itineraryId));
        }

        if (requestedItineraryId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedItineraryId));
        }

        if (travelerUserId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(travelerUserId));
        }

        if (startIdempotencyKey == Guid.Empty)
        {
            throw new ArgumentException("An idempotency key is required.", nameof(startIdempotencyKey));
        }

        EnsureUtc(startedAtUtc, nameof(startedAtUtc));
        EnsureUtc(expiresAtUtc, nameof(expiresAtUtc));
        if (expiresAtUtc <= startedAtUtc)
        {
            throw new ArgumentException("The session must expire after it starts.", nameof(expiresAtUtc));
        }

        ArgumentNullException.ThrowIfNull(items);
        var orderedItems = items.OrderBy(item => item.SequenceNo).ToArray();
        if (orderedItems.Length == 0)
        {
            throw new ArgumentException("At least one navigable item is required.", nameof(items));
        }

        if (orderedItems.Select(item => item.SequenceNo).Distinct().Count() != orderedItems.Length
            || orderedItems.Select(item => item.ItineraryItemId).Distinct().Count() != orderedItems.Length)
        {
            throw new ArgumentException("Navigation item identity and sequence must be unique.", nameof(items));
        }

        var session = new TripSession
        {
            ItineraryId = itineraryId,
            RequestedItineraryId = requestedItineraryId,
            TravelerUserId = travelerUserId,
            StartIdempotencyKey = startIdempotencyKey,
            FsmState = NavigatingState,
            StartedAtUtc = startedAtUtc,
            ExpiresAtUtc = expiresAtUtc,
        };

        foreach (var item in orderedItems)
        {
            item.AttachTo(session);
            session._items.Add(item);
        }

        session.RecordTransition(
            fromState: null,
            NavigatingState,
            TripStateHistory.NavigationStartedReason,
            TripStateHistory.TriggeredByTraveler,
            startedAtUtc);
        return session;
    }

    /// <summary>The lowest sequence number a new snapshot row may take: one after the highest row currently held.</summary>
    public int NextItemSequenceNo => _items.Count == 0 ? 1 : _items.Max(item => item.SequenceNo) + 1;

    /// <summary>
    /// UC-15 step 1 of a reroute: drops every Pending snapshot row and returns them. Reached and Skipped rows
    /// are history and stay. A terminal session is left alone.
    /// </summary>
    public IReadOnlyList<TripSessionItem> RemovePendingItems()
    {
        if (IsTerminal)
        {
            return [];
        }

        var pending = _items.Where(item => item.Status == TripSessionItem.PendingStatus).ToArray();
        foreach (var item in pending)
        {
            _items.Remove(item);
        }

        return pending;
    }

    /// <summary>
    /// UC-15 step 2 of a reroute: binds the session to the rerouted itinerary version and adds its remaining
    /// rows. Requires <see cref="RemovePendingItems"/> first. The FSM state, the exploring item and the requested
    /// itinerary id do not change; one history row records the rebind.
    /// </summary>
    public void AttachRerouteItems(
        long newItineraryId,
        IReadOnlyList<TripSessionItem> newItems,
        DateTimeOffset nowUtc)
    {
        if (newItineraryId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(newItineraryId));
        }

        ArgumentNullException.ThrowIfNull(newItems);
        EnsureUtc(nowUtc, nameof(nowUtc));
        if (IsTerminal)
        {
            throw new InvalidOperationException("A finished session cannot be rerouted.");
        }

        if (_items.Any(item => item.Status == TripSessionItem.PendingStatus))
        {
            throw new InvalidOperationException("Remove the pending items before attaching the rerouted ones.");
        }

        if (newItems.Count == 0)
        {
            throw new ArgumentException("A rerouted plan needs at least one remaining item.", nameof(newItems));
        }

        // Gaps are legal: a rest stop without a POI takes a sequence number but is not a session row.
        var ordered = newItems.OrderBy(item => item.SequenceNo).ToArray();
        var firstAllowed = NextItemSequenceNo;
        if (ordered[0].SequenceNo < firstAllowed
            || ordered.Select(item => item.SequenceNo).Distinct().Count() != ordered.Length)
        {
            throw new ArgumentException(
                "Rerouted items must sort after every kept item and have distinct sequence numbers.",
                nameof(newItems));
        }

        var heldIds = _items.Select(item => item.ItineraryItemId).ToHashSet();
        if (ordered.Select(item => item.ItineraryItemId).Distinct().Count() != ordered.Length
            || ordered.Any(item => heldIds.Contains(item.ItineraryItemId)))
        {
            throw new ArgumentException("An itinerary item may appear only once in the session.", nameof(newItems));
        }

        foreach (var item in ordered)
        {
            item.AttachTo(this);
            _items.Add(item);
        }

        ItineraryId = newItineraryId;
        RecordTransition(
            FsmState,
            FsmState,
            TripStateHistory.RerouteAcceptedReason,
            TripStateHistory.TriggeredByTraveler,
            nowUtc);
    }

    public TripSessionProgressOutcome ReachItem(long itineraryItemId, DateTimeOffset reachedAtUtc)
    {
        EnsureUtc(reachedAtUtc, nameof(reachedAtUtc));
        if (FsmState == InterruptedState)
            return TripSessionProgressOutcome.SessionInterrupted;
        var target = FindItem(itineraryItemId);
        if (target is null)
        {
            return TripSessionProgressOutcome.NotInSnapshot;
        }

        if (target.Status == TripSessionItem.ReachedStatus)
        {
            return TripSessionProgressOutcome.Replayed;
        }

        if (IsTerminal)
        {
            return FsmState == InterruptedState
                ? TripSessionProgressOutcome.SessionInterrupted
                : TripSessionProgressOutcome.SessionCompleted;
        }

        target.MarkReached(reachedAtUtc);

        // Report 3 V2 PC-03: the session closes when its last outstanding item is reached. Only
        // a route whose every item was reached is RouteFinished; skipped items keep it open.
        if (HasReachedEveryItem)
        {
            Complete(RouteFinishedReason, TripStateHistory.TriggeredByTraveler, reachedAtUtc);
            return TripSessionProgressOutcome.Applied;
        }

        ExploringItemId = itineraryItemId;
        if (FsmState != ExploringState)
        {
            RecordTransition(
                FsmState,
                ExploringState,
                TripStateHistory.ItemReachedReason,
                TripStateHistory.TriggeredByTraveler,
                reachedAtUtc);
        }

        return TripSessionProgressOutcome.Applied;
    }

    public TripSessionProgressOutcome SkipItem(long itineraryItemId, DateTimeOffset skippedAtUtc)
    {
        EnsureUtc(skippedAtUtc, nameof(skippedAtUtc));
        if (FsmState == InterruptedState)
            return TripSessionProgressOutcome.SessionInterrupted;
        var target = FindItem(itineraryItemId);
        if (target is null)
        {
            return TripSessionProgressOutcome.NotInSnapshot;
        }

        if (target.Status == TripSessionItem.ReachedStatus)
        {
            return TripSessionProgressOutcome.AlreadyReached;
        }

        if (target.Status == TripSessionItem.SkippedStatus)
        {
            return TripSessionProgressOutcome.Replayed;
        }

        if (IsTerminal)
        {
            return FsmState == InterruptedState
                ? TripSessionProgressOutcome.SessionInterrupted
                : TripSessionProgressOutcome.SessionCompleted;
        }

        target.MarkSkipped(skippedAtUtc);
        return TripSessionProgressOutcome.Applied;
    }

    public TripSessionProgressOutcome Depart(DateTimeOffset departedAtUtc)
    {
        EnsureUtc(departedAtUtc, nameof(departedAtUtc));
        if (IsTerminal)
        {
            return FsmState == InterruptedState
                ? TripSessionProgressOutcome.SessionInterrupted
                : TripSessionProgressOutcome.SessionCompleted;
        }

        if (FsmState != ExploringState)
        {
            return TripSessionProgressOutcome.Replayed;
        }

        ExploringItemId = null;
        RecordTransition(
            FsmState,
            NavigatingState,
            TripStateHistory.TravelerDepartedReason,
            TripStateHistory.TriggeredByTraveler,
            departedAtUtc);
        return TripSessionProgressOutcome.Applied;
    }

    public bool Finish(DateTimeOffset finishedAtUtc)
    {
        EnsureUtc(finishedAtUtc, nameof(finishedAtUtc));
        if (IsTerminal)
        {
            return false;
        }

        // A fully reached route has already closed itself, so an explicit finish is always a stop,
        // even when only skipped items (or nothing at all) remain unreached.
        Complete(TravelerStoppedReason, TripStateHistory.TriggeredByTraveler, finishedAtUtc);
        return true;
    }

    public bool RevokeGroupAccess(DateTimeOffset revokedAtUtc)
    {
        EnsureUtc(revokedAtUtc, nameof(revokedAtUtc));
        if (IsTerminal)
        {
            return false;
        }

        Complete(GroupAccessRevokedReason, TripStateHistory.TriggeredBySystem, revokedAtUtc);
        return true;
    }

    public bool ExpireIfDue(DateTimeOffset nowUtc)
    {
        EnsureUtc(nowUtc, nameof(nowUtc));
        if (IsTerminal || ExpiresAtUtc is not { } expiresAtUtc || nowUtc < expiresAtUtc)
        {
            return false;
        }

        Complete(ExpiredReason, TripStateHistory.TriggeredBySystem, expiresAtUtc);
        return true;
    }

    public bool InterruptForEmergency(DateTimeOffset interruptedAtUtc, string reason)
    {
        EnsureUtc(interruptedAtUtc, nameof(interruptedAtUtc));
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (IsTerminal) return false;

        CompletionReason = reason.Trim();
        EndedAtUtc = interruptedAtUtc;
        ExploringItemId = null;
        RecordTransition(FsmState, InterruptedState, CompletionReason,
            TripStateHistory.TriggeredBySystem, interruptedAtUtc);
        return true;
    }

    /// <summary>
    /// UC-70: stores the latest synchronized device position. The caller decides whether the point is newer than
    /// the ones already logged (the session does not hold its location history); the FSM, the exploring item and
    /// the snapshot rows are never touched.
    /// </summary>
    public void RecordPosition(decimal latitude, decimal longitude)
    {
        if (latitude is < -90 or > 90)
        {
            throw new ArgumentOutOfRangeException(nameof(latitude));
        }

        if (longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(longitude));
        }

        CurrentLatitude = latitude;
        CurrentLongitude = longitude;
    }

    /// <summary>UC-70: stamps the moment the device data was last applied by an offline synchronization.</summary>
    public void MarkSynced(DateTimeOffset nowUtc)
    {
        EnsureUtc(nowUtc, nameof(nowUtc));
        LastSyncedAtUtc = nowUtc;
    }

    /// <summary>
    /// UC-70: <see cref="ResolveEventTime"/> for a record replayed after the phone was offline. The result never
    /// exceeds <see cref="ExpiresAtUtc"/>, so a fall-back to the server clock on a session that is already past its
    /// expiry cannot store a time after the moment the session ends (R3).
    /// </summary>
    public DateTimeOffset ResolveOfflineEventTime(
        DateTimeOffset? occurredAtUtc,
        DateTimeOffset nowUtc,
        TimeSpan clockSkewTolerance)
    {
        var resolved = ResolveEventTime(occurredAtUtc, nowUtc, clockSkewTolerance);
        return ExpiresAtUtc is { } expiresAtUtc && resolved > expiresAtUtc ? expiresAtUtc : resolved;
    }

    /// <summary>
    /// Resolves the time of a Traveler action: a device-observed time is kept only when it is not
    /// earlier than the session's causal watermark (so an offline event replayed late cannot be
    /// stored before an event the Backend already recorded) and not later than the server clock
    /// plus the tolerated skew. Items and state history must be loaded.
    /// </summary>
    public DateTimeOffset ResolveEventTime(
        DateTimeOffset? occurredAtUtc,
        DateTimeOffset nowUtc,
        TimeSpan clockSkewTolerance)
    {
        EnsureUtc(nowUtc, nameof(nowUtc));
        if (occurredAtUtc is not { } occurred)
        {
            return nowUtc;
        }

        var occurredUtc = occurred.ToUniversalTime();
        if ((CausalWatermark() is { } watermark && occurredUtc < watermark)
            || occurredUtc > nowUtc + clockSkewTolerance)
        {
            return nowUtc;
        }

        return occurredUtc < nowUtc ? occurredUtc : nowUtc;
    }

    /// <summary>
    /// The latest recorded navigation event: the start, every state transition, and every item
    /// reach or skip. Item events count separately because a reach while Exploring and every skip
    /// change no state and therefore write no history row.
    /// </summary>
    private DateTimeOffset? CausalWatermark() =>
        _stateHistory.Select(history => (DateTimeOffset?)history.ChangedAtUtc)
            .Concat(_items.Select(item => item.ReachedAtUtc))
            .Concat(_items.Select(item => item.SkippedAtUtc))
            .Append(StartedAtUtc)
            .Max();

    private TripSessionItem? FindItem(long itineraryItemId) =>
        _items.SingleOrDefault(item => item.ItineraryItemId == itineraryItemId);

    private void Complete(string reason, string triggeredBy, DateTimeOffset changedAtUtc)
    {
        CompletionReason = reason;
        EndedAtUtc = changedAtUtc;
        ExploringItemId = null;
        RecordTransition(FsmState, CompletedState, reason, triggeredBy, changedAtUtc);
    }

    private void RecordTransition(
        string? fromState,
        string toState,
        string reason,
        string triggeredBy,
        DateTimeOffset changedAtUtc)
    {
        FsmState = toState;
        _stateHistory.Add(TripStateHistory.Transition(
            this,
            fromState,
            toState,
            reason,
            triggeredBy,
            changedAtUtc));
    }

    private static void EnsureUtc(DateTimeOffset value, string parameterName)
    {
        if (value.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The timestamp must be UTC.", parameterName);
        }
    }
}

public enum TripSessionProgressOutcome
{
    Applied = 1,
    Replayed = 2,
    NotInSnapshot = 3,
    AlreadyReached = 4,
    SessionCompleted = 5,
    SessionInterrupted = 6,
}