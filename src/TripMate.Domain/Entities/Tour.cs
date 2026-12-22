using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>
/// Read model for a reusable tour template stored in commerce.Tours.
/// Tour creation and publication transitions belong to their owning use cases.
/// </summary>
public class Tour : BaseEntity
{
    public const int TitleMaxLength = 200;
    public const int RejectionReasonMaxLength = 500;
    public const int TimeZoneIdMaxLength = 100;
    public const int TermsMaxLength = 4000;
    public const int MaxDestinations = 10;
    public const int DestinationSummaryMaxLength = 300;
    public const string DestinationCollation = "Vietnamese_100_CI_AS";
    public const int PreferenceJsonMaxLength = 1000;
    public const decimal MinDepositPercent = 10m;
    public const decimal MaxDepositPercent = 90m;
    public const int MinBalanceDueDaysBeforeDeparture = 4;
    public const int MaxBalanceDueDaysBeforeDeparture = 180;

    private readonly List<TourSchedule> _schedules = [];
    private readonly List<TourDestination> _destinations = [];
    private readonly List<TourItineraryItem> _itineraryItems = [];
    private readonly List<TourCancellationPolicyRule> _cancellationPolicyRules = [];
    private readonly List<TourMedia> _media = [];
    private readonly List<TourMediaUploadOperation> _mediaUploadOperations = [];
    private readonly List<TourMarketPriceReference> _marketPriceReferences = [];

    private Tour()
    {
    }

    public long OperatorUserId { get; private set; }

    /// <summary>Stable root for all revisions of the same logical tour.</summary>
    public long? VersionRootTourId { get; private set; }

    public int VersionNo { get; private set; } = 1;

    public OperatorProfile OperatorProfile { get; private set; } = null!;

    public int? CategoryId { get; private set; }

    public TourCategory? Category { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string DestinationSummary { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public decimal BasePrice { get; private set; }

    public int DurationDays { get; private set; }

    public string? TimeZoneId { get; private set; }

    public TransportMode? TransportMode { get; private set; }

    public string? Highlights { get; private set; }

    public string? Inclusions { get; private set; }

    public string? Exclusions { get; private set; }

    public string? TravellerRequirements { get; private set; }

    /// <summary>
    /// Operator-declared sightseeing intensity, compared against the traveler's
    /// <see cref="TravelerProfile.TravelPace"/> by tour-recommendation scoring.
    /// </summary>
    public TravelerPace? PaceLevel { get; private set; }

    /// <summary>
    /// Operator-declared JSON array of <see cref="TransportMode"/> names the tour can
    /// accommodate, compared against <see cref="TravelerProfile.PreferredTransportMode"/>.
    /// </summary>
    public string? SupportedTransportModesJson { get; private set; }

    /// <summary>
    /// Operator-declared JSON array of canonical food-preference keys (see
    /// TravelerPreferenceKeys.FoodPreferences) the tour can accommodate, compared against
    /// <see cref="TravelerProfile.FoodPreferencesJson"/>.
    /// </summary>
    public string? DietaryAccommodationsJson { get; private set; }

    public long? CancellationPolicyTemplateId { get; private set; }

    public bool AllowDeposit { get; private set; }

    public decimal? DepositPercent { get; private set; }

    public int? BalanceDueDaysBeforeDeparture { get; private set; }

    public TourStatus Status { get; private set; }

    public DateTimeOffset? SubmittedAtUtc { get; private set; }

    public string? SubmissionNote { get; private set; }

    public string? RejectionReason { get; private set; }

    public long? ReviewedBy { get; private set; }

    public User? Reviewer { get; private set; }

    public DateTimeOffset? ReviewedAtUtc { get; private set; }

    public DateTimeOffset? PublishedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public IReadOnlyCollection<TourSchedule> Schedules => _schedules.AsReadOnly();

    public IReadOnlyCollection<TourDestination> Destinations => _destinations.AsReadOnly();

    public IReadOnlyCollection<TourItineraryItem> ItineraryItems => _itineraryItems.AsReadOnly();

    public IReadOnlyCollection<TourCancellationPolicyRule> CancellationPolicyRules =>
        _cancellationPolicyRules.AsReadOnly();

    public IReadOnlyCollection<TourMedia> Media => _media.AsReadOnly();

    public IReadOnlyCollection<TourMediaUploadOperation> MediaUploadOperations =>
        _mediaUploadOperations.AsReadOnly();

    public IReadOnlyCollection<TourMarketPriceReference> MarketPriceReferences =>
        _marketPriceReferences.AsReadOnly();

    public static Tour CreateDraft(long operatorUserId, int? categoryId, string title,
        string description, decimal basePrice, int durationDays,
        IEnumerable<long> destinationIds, string destinationSummary,
        CancellationPolicyTemplate cancellationPolicy,
        IEnumerable<TourItineraryItem> itineraryItems,
        IEnumerable<TourSchedule> schedules, DateTimeOffset nowUtc,
        string? inclusions = null, string? exclusions = null,
        string? highlights = null, string? travellerRequirements = null, string? timeZoneId = null,
        bool allowDeposit = false, decimal? depositPercent = null, int? balanceDueDaysBeforeDeparture = null,
        TransportMode? transportMode = null)
    {
        if (operatorUserId <= 0) throw new ArgumentOutOfRangeException(nameof(operatorUserId));
        if (categoryId <= 0) throw new ArgumentOutOfRangeException(nameof(categoryId));
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > TitleMaxLength)
            throw new ArgumentException("A valid title is required.", nameof(title));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("A description is required.", nameof(description));
        EnsureWholeVnd(basePrice, nameof(basePrice));
        if (durationDays <= 0) throw new ArgumentOutOfRangeException(nameof(durationDays));
        if (transportMode.HasValue && !Enum.IsDefined(transportMode.Value))
            throw new ArgumentOutOfRangeException(nameof(transportMode));
        var items = itineraryItems?.ToArray() ?? throw new ArgumentNullException(nameof(itineraryItems));
        var departures = schedules?.ToArray() ?? throw new ArgumentNullException(nameof(schedules));
        if (items.Length == 0) throw new ArgumentException("At least one itinerary item is required.", nameof(itineraryItems));
        if (departures.Length == 0) throw new ArgumentException("At least one schedule is required.", nameof(schedules));
        if (items.GroupBy(item => (item.DayNo, item.SequenceNo)).Any(group => group.Count() > 1))
            throw new ArgumentException("Itinerary ordering must be unique.", nameof(itineraryItems));
        if (items.Any(item => item.DayNo > durationDays))
            throw new ArgumentException(
                "Each itinerary day must be within the tour duration.",
                nameof(itineraryItems));

        var tour = new Tour
        {
            OperatorUserId = operatorUserId,
            CategoryId = categoryId,
            Title = title.Trim(),
            Description = description.Trim(),
            BasePrice = decimal.Round(basePrice, 2, MidpointRounding.AwayFromZero),
            DurationDays = durationDays,
            Inclusions = NormalizeTerms(inclusions, nameof(inclusions)),
            Exclusions = NormalizeTerms(exclusions, nameof(exclusions)),
            Highlights = NormalizeTerms(highlights, nameof(highlights)),
            TravellerRequirements = NormalizeTerms(travellerRequirements, nameof(travellerRequirements)),
            TimeZoneId = NormalizeTimeZoneId(timeZoneId),
            TransportMode = transportMode,
            Status = TourStatus.Draft,
            CreatedAtUtc = nowUtc.ToUniversalTime(),
            UpdatedAtUtc = nowUtc.ToUniversalTime(),
        };
        tour.ApplyDepositTerms(allowDeposit, depositPercent, balanceDueDaysBeforeDeparture);
        tour.ReplaceDraftDestinations(destinationIds, destinationSummary);
        tour.ApplyCancellationPolicySnapshot(cancellationPolicy, nowUtc);
        foreach (var item in items) { item.AttachTo(tour); tour._itineraryItems.Add(item); }
        foreach (var schedule in departures) { schedule.AttachTo(tour); tour._schedules.Add(schedule); }
        return tour;
    }

    /// <summary>Sets immutable revision lineage immediately after the database has allocated the tour id.</summary>
    public void SetVersionLineage(long versionRootTourId, int versionNo)
    {
        if (versionRootTourId <= 0) throw new ArgumentOutOfRangeException(nameof(versionRootTourId));
        if (versionNo <= 0) throw new ArgumentOutOfRangeException(nameof(versionNo));
        if (VersionRootTourId.HasValue) throw new InvalidOperationException("Tour version lineage is immutable.");
        VersionRootTourId = versionRootTourId;
        VersionNo = versionNo;
    }

    public void ClearVersionRootForDelete()
    {
        if (Status is not (TourStatus.Draft or TourStatus.Rejected))
        {
            throw new InvalidOperationException("Only Draft or Rejected tours can clear version lineage for deletion.");
        }

        VersionRootTourId = null;
    }

    public void SubmitForReview(DateTimeOffset submittedAtUtc, string? submissionNote = null)
    {
        if (Status is not (TourStatus.Draft or TourStatus.Rejected))
        {
            throw new InvalidOperationException("Only Draft or Rejected tours can be submitted for review.");
        }

        string? normalizedNote = NormalizeTerms(submissionNote, nameof(submissionNote));
        SubmittedAtUtc = submittedAtUtc.ToUniversalTime();
        SubmissionNote = normalizedNote;
        Status = TourStatus.Pending;
        RejectionReason = null;
        ReviewedBy = null;
        ReviewedAtUtc = null;
        UpdatedAtUtc = submittedAtUtc.ToUniversalTime();
    }

    public void UpdateDraft(
        int? categoryId,
        string title,
        string description,
        decimal basePrice,
        int durationDays,
        string? inclusions,
        string? exclusions,
        DateTimeOffset updatedAtUtc,
        string? highlights = null,
        string? travellerRequirements = null,
        string? timeZoneId = null,
        bool allowDeposit = false,
        decimal? depositPercent = null,
        int? balanceDueDaysBeforeDeparture = null,
        TransportMode? transportMode = null)
    {
        if (Status is not (TourStatus.Draft or TourStatus.Rejected))
        {
            throw new InvalidOperationException("Only Draft or Rejected tours can be updated.");
        }

        if (categoryId <= 0) throw new ArgumentOutOfRangeException(nameof(categoryId));
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > TitleMaxLength)
            throw new ArgumentException("A valid title is required.", nameof(title));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("A description is required.", nameof(description));
        EnsureWholeVnd(basePrice, nameof(basePrice));
        if (durationDays <= 0) throw new ArgumentOutOfRangeException(nameof(durationDays));
        if (transportMode.HasValue && !Enum.IsDefined(transportMode.Value))
            throw new ArgumentOutOfRangeException(nameof(transportMode));
        string? normalizedInclusions = NormalizeTerms(inclusions, nameof(inclusions));
        string? normalizedExclusions = NormalizeTerms(exclusions, nameof(exclusions));
        string? normalizedHighlights = NormalizeTerms(highlights, nameof(highlights));
        string? normalizedRequirements = NormalizeTerms(travellerRequirements, nameof(travellerRequirements));
        string normalizedTimeZone = NormalizeTimeZoneId(timeZoneId);

        CategoryId = categoryId;
        Title = title.Trim();
        Description = description.Trim();
        BasePrice = decimal.Round(basePrice, 2, MidpointRounding.AwayFromZero);
        DurationDays = durationDays;
        Inclusions = normalizedInclusions;
        Exclusions = normalizedExclusions;
        Highlights = normalizedHighlights;
        TravellerRequirements = normalizedRequirements;
        TimeZoneId = normalizedTimeZone;
        TransportMode = transportMode;
        ApplyDepositTerms(allowDeposit, depositPercent, balanceDueDaysBeforeDeparture);
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
    }

    private void ApplyDepositTerms(bool allowDeposit, decimal? depositPercent, int? balanceDueDaysBeforeDeparture)
    {
        if (!allowDeposit)
        {
            AllowDeposit = false;
            DepositPercent = null;
            BalanceDueDaysBeforeDeparture = null;
            return;
        }

        if (depositPercent is null or < MinDepositPercent or > MaxDepositPercent)
        {
            throw new ArgumentOutOfRangeException(
                nameof(depositPercent),
                $"Deposit percentage must be between {MinDepositPercent}% and {MaxDepositPercent}%.");
        }

        if (balanceDueDaysBeforeDeparture is null or < MinBalanceDueDaysBeforeDeparture or > MaxBalanceDueDaysBeforeDeparture)
        {
            throw new ArgumentOutOfRangeException(
                nameof(balanceDueDaysBeforeDeparture),
                $"Balance due days must be between {MinBalanceDueDaysBeforeDeparture} and {MaxBalanceDueDaysBeforeDeparture} days before departure.");
        }

        AllowDeposit = true;
        DepositPercent = decimal.Round(depositPercent.Value, 2, MidpointRounding.AwayFromZero);
        BalanceDueDaysBeforeDeparture = balanceDueDaysBeforeDeparture.Value;
    }

    /// <summary>
    /// Sets the operator-declared pace/transport/diet accommodation used by tour-recommendation
    /// scoring. All three are optional; a null/empty value leaves that dimension out of scoring
    /// rather than treating the tour as a mismatch (existing tours keep NULL, unaffected).
    /// </summary>
    public void SetRecommendationAttributes(
        TravelerPace? paceLevel,
        string? supportedTransportModesJson,
        string? dietaryAccommodationsJson,
        DateTimeOffset updatedAtUtc)
    {
        if (Status is not (TourStatus.Draft or TourStatus.Rejected))
        {
            throw new InvalidOperationException("Only Draft or Rejected tours can be updated.");
        }

        PaceLevel = paceLevel;
        SupportedTransportModesJson = NormalizePreferenceJson(
            supportedTransportModesJson, nameof(supportedTransportModesJson));
        DietaryAccommodationsJson = NormalizePreferenceJson(
            dietaryAccommodationsJson, nameof(dietaryAccommodationsJson));
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
    }

    /// <summary>
    /// Replaces the ordered destination list. The order of <paramref name="destinationIds"/> is the
    /// display order (sequence_no 1..n). Callers that replace persisted rows must delete the old links
    /// and save before calling this, so SQL unique indexes never see old and new rows together.
    /// </summary>
    public void ReplaceDraftDestinations(IEnumerable<long> destinationIds, string destinationSummary)
    {
        if (Status is not (TourStatus.Draft or TourStatus.Rejected))
        {
            throw new InvalidOperationException("Only Draft or Rejected tours can be updated.");
        }

        long[] ids = destinationIds?.ToArray() ?? throw new ArgumentNullException(nameof(destinationIds));
        if (ids.Length == 0 || ids.Length > MaxDestinations)
            throw new ArgumentException(
                $"Between 1 and {MaxDestinations} destinations are required.", nameof(destinationIds));
        if (ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Destinations must be unique valid ids.", nameof(destinationIds));

        if (string.IsNullOrWhiteSpace(destinationSummary) || destinationSummary.Trim().Length > DestinationSummaryMaxLength)
            throw new ArgumentException("A valid destination summary is required.", nameof(destinationSummary));

        DestinationSummary = destinationSummary.Trim();
        _destinations.Clear();
        for (int index = 0; index < ids.Length; index++)
        {
            _destinations.Add(TourDestination.Create(this, ids[index], index + 1));
        }
    }

    public void ReplaceDraftChildren(
        IEnumerable<TourItineraryItem> itineraryItems,
        IEnumerable<TourSchedule> schedules)
    {
        if (Status is not (TourStatus.Draft or TourStatus.Rejected))
        {
            throw new InvalidOperationException("Only Draft or Rejected tours can be updated.");
        }

        var items = itineraryItems?.ToArray() ?? throw new ArgumentNullException(nameof(itineraryItems));
        var departures = schedules?.ToArray() ?? throw new ArgumentNullException(nameof(schedules));
        if (items.Length == 0) throw new ArgumentException("At least one itinerary item is required.", nameof(itineraryItems));
        if (departures.Length == 0) throw new ArgumentException("At least one schedule is required.", nameof(schedules));
        if (items.Any(item => item.DayNo > DurationDays) ||
            items.GroupBy(item => (item.DayNo, item.SequenceNo)).Any(group => group.Count() > 1))
        {
            throw new ArgumentException("The itinerary ordering is invalid.", nameof(itineraryItems));
        }

        _itineraryItems.Clear();
        _schedules.Clear();
        foreach (TourItineraryItem item in items)
        {
            item.AttachTo(this);
            _itineraryItems.Add(item);
        }
        foreach (TourSchedule schedule in departures)
        {
            schedule.AttachTo(this);
            _schedules.Add(schedule);
        }
    }

    /// <summary>
    /// The only place a cancellation-policy snapshot is written: copies the template's ordered cutoff
    /// rules onto the tour so later template edits cannot change an existing offer.
    /// </summary>
    public void ApplyCancellationPolicySnapshot(CancellationPolicyTemplate template, DateTimeOffset updatedAtUtc)
    {
        if (Status is not (TourStatus.Draft or TourStatus.Rejected))
        {
            throw new InvalidOperationException("Only Draft or Rejected tours can be updated.");
        }

        ArgumentNullException.ThrowIfNull(template);
        if (!template.IsActive || template.Rules.Count == 0)
            throw new ArgumentException("An active cancellation policy with rules is required.", nameof(template));

        _cancellationPolicyRules.Clear();
        foreach (var rule in template.Rules)
        {
            _cancellationPolicyRules.Add(
                TourCancellationPolicyRule.Create(this, rule.DaysBeforeDeparture, rule.CancellationFeePercent));
        }

        CancellationPolicyTemplateId = template.Id;
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
    }

    public void Approve(long reviewerUserId, DateTimeOffset reviewedAtUtc, DateTimeOffset? publishedAtUtc = null)
    {
        if (Status != TourStatus.Pending) throw new InvalidOperationException("Only Pending tours can be approved.");
        if (reviewerUserId <= 0) throw new ArgumentOutOfRangeException(nameof(reviewerUserId));
        var normalizedReviewedAtUtc = reviewedAtUtc.ToUniversalTime();
        Status = TourStatus.Approved;
        ReviewedBy = reviewerUserId;
        ReviewedAtUtc = normalizedReviewedAtUtc;
        PublishedAtUtc = publishedAtUtc?.ToUniversalTime();
        RejectionReason = null;
        UpdatedAtUtc = normalizedReviewedAtUtc;
    }

    public void Reject(long reviewerUserId, string reason, DateTimeOffset reviewedAtUtc)
    {
        if (Status != TourStatus.Pending) throw new InvalidOperationException("Only Pending tours can be rejected.");
        if (reviewerUserId <= 0) throw new ArgumentOutOfRangeException(nameof(reviewerUserId));
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > RejectionReasonMaxLength)
            throw new ArgumentException("A valid rejection reason is required.", nameof(reason));
        Status = TourStatus.Rejected;
        ReviewedBy = reviewerUserId;
        ReviewedAtUtc = reviewedAtUtc.ToUniversalTime();
        RejectionReason = reason.Trim();
        UpdatedAtUtc = ReviewedAtUtc.Value;
    }

    public void Publish(long reviewerUserId, DateTimeOffset publishedAtUtc)
    {
        if (Status != TourStatus.Approved) throw new InvalidOperationException("Only Approved tours can be published.");
        if (reviewerUserId <= 0) throw new ArgumentOutOfRangeException(nameof(reviewerUserId));
        Status = TourStatus.Published;
        PublishedAtUtc = publishedAtUtc.ToUniversalTime();
        UpdatedAtUtc = PublishedAtUtc.Value;
    }

    public bool CanUnpublish(DateTimeOffset asOfUtc)
    {
        var normalizedAsOfUtc = asOfUtc.ToUniversalTime();
        return Status == TourStatus.Published
            || (Status == TourStatus.Approved
                && PublishedAtUtc.HasValue
                && PublishedAtUtc.Value <= normalizedAsOfUtc);
    }

    public void Unpublish(DateTimeOffset unpublishedAtUtc)
    {
        var normalizedUnpublishedAtUtc = unpublishedAtUtc.ToUniversalTime();
        if (!CanUnpublish(normalizedUnpublishedAtUtc))
            throw new InvalidOperationException("Only Published or publicly active Approved tours can be unpublished.");
        Status = TourStatus.Inactive;
        UpdatedAtUtc = normalizedUnpublishedAtUtc;
    }

    public bool CanAcceptAdditionalDeparture(DateTimeOffset asOfUtc)
    {
        var normalizedAsOfUtc = asOfUtc.ToUniversalTime();
        return Status == TourStatus.Published
            || (Status == TourStatus.Approved
                && PublishedAtUtc.HasValue
                && PublishedAtUtc.Value <= normalizedAsOfUtc);
    }

    public void AddDeparture(TourSchedule schedule, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var normalizedNow = nowUtc.ToUniversalTime();
        if (!CanAcceptAdditionalDeparture(normalizedNow))
        {
            throw new InvalidOperationException(
                "Only an approved and published tour can accept additional departures.");
        }

        schedule.AttachTo(this);
        _schedules.Add(schedule);
        UpdatedAtUtc = normalizedNow;
    }

    /// <summary>
    /// Applies an approved <c>TourPendingChangeSet</c>'s proposed values to this live tour
    /// (TM-82, spec §4.2). Only Approved/Published tours accept this; it never touches
    /// Status/ReviewedBy/ReviewedAtUtc/PublishedAtUtc (BR-103/UC-36 PC-02).
    ///
    /// Schedules are reconciled by id rather than destroyed and recreated (unlike
    /// <see cref="ReplaceDraftChildren"/>, which only ever runs against a Draft/Rejected tour that
    /// cannot yet have any booking): a proposed schedule whose <see cref="TourSchedule.Id"/> matches
    /// an existing one is updated in place, preserving that id and its
    /// <see cref="TourSchedule.ReservedCapacity"/>; a proposed schedule with no matching id (default
    /// <c>0</c>, per <see cref="BaseEntity"/>) is added as new; an existing schedule missing from
    /// the proposed set is removed only when it has zero <see cref="TourSchedule.ReservedCapacity"/>
    /// — one with any sold slots is always kept, so <see cref="Booking.TourScheduleId"/> never
    /// dangles and BR-61 is never defeated by a silent removal. A schedule whose id is in
    /// <paramref name="protectedScheduleIds"/> is kept too. The caller must explicitly delete
    /// whichever schedules this method drops from <see cref="Schedules"/> (required NO ACTION FK).
    /// </summary>
    public void ApplyPendingChange(
        int? categoryId,
        string title,
        string description,
        decimal basePrice,
        int durationDays,
        string? inclusions,
        string? exclusions,
        string? highlights,
        string? travellerRequirements,
        string? timeZoneId,
        IEnumerable<long> destinationIds,
        string destinationSummary,
        CancellationPolicyTemplate cancellationPolicy,
        IEnumerable<TourItineraryItem> itineraryItems,
        IEnumerable<TourSchedule> schedules,
        DateTimeOffset appliedAtUtc,
        TransportMode? transportMode = null,
        IReadOnlyCollection<long>? protectedScheduleIds = null)
    {
        if (Status is not (TourStatus.Approved or TourStatus.Published))
        {
            throw new InvalidOperationException("Only Approved or Published tours accept a pending change.");
        }

        if (categoryId <= 0) throw new ArgumentOutOfRangeException(nameof(categoryId));
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > TitleMaxLength)
            throw new ArgumentException("A valid title is required.", nameof(title));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("A description is required.", nameof(description));
        EnsureWholeVnd(basePrice, nameof(basePrice));
        if (durationDays <= 0) throw new ArgumentOutOfRangeException(nameof(durationDays));
        if (transportMode.HasValue && !Enum.IsDefined(transportMode.Value))
            throw new ArgumentOutOfRangeException(nameof(transportMode));

        var normalizedAppliedAtUtc = appliedAtUtc.ToUniversalTime();

        CategoryId = categoryId;
        Title = title.Trim();
        Description = description.Trim();
        BasePrice = decimal.Round(basePrice, 2, MidpointRounding.AwayFromZero);
        DurationDays = durationDays;
        Inclusions = NormalizeTerms(inclusions, nameof(inclusions));
        Exclusions = NormalizeTerms(exclusions, nameof(exclusions));
        Highlights = NormalizeTerms(highlights, nameof(highlights));
        TravellerRequirements = NormalizeTerms(travellerRequirements, nameof(travellerRequirements));
        TimeZoneId = NormalizeTimeZoneId(timeZoneId);
        TransportMode = transportMode;

        ReconcileSchedules(schedules, normalizedAppliedAtUtc, protectedScheduleIds);
        ApplyPendingItineraryItems(itineraryItems);
        ReplaceDraftDestinationsCore(destinationIds, destinationSummary);
        ApplyCancellationPolicySnapshotCore(cancellationPolicy);

        UpdatedAtUtc = normalizedAppliedAtUtc;
    }

    private void ReconcileSchedules(
        IEnumerable<TourSchedule> proposedSchedules, DateTimeOffset nowUtc, IReadOnlyCollection<long>? protectedScheduleIds)
    {
        var proposed = proposedSchedules?.ToArray() ?? throw new ArgumentNullException(nameof(proposedSchedules));
        if (proposed.Length == 0) throw new ArgumentException("At least one schedule is required.", nameof(proposedSchedules));

        var proposedIds = proposed.Where(schedule => schedule.Id != 0).Select(schedule => schedule.Id).ToHashSet();
        // spec §3 point D: a past-departure schedule is never removed by reconciliation, even when
        // it carries no reservations — only a future schedule with no reservations is prunable.
        // TM-82 amendment 1: a schedule still referenced elsewhere (booking history, emergency
        // cancellation, weather review, add-departure receipt) is also kept, since those foreign
        // keys are NO ACTION. Only the caller can know that, so it passes the ids in.
        var protectedIds = protectedScheduleIds?.ToHashSet() ?? [];
        var removable = _schedules
            .Where(existing => !proposedIds.Contains(existing.Id) && existing.ReservedCapacity == 0
                && existing.StartAtUtc > nowUtc && !protectedIds.Contains(existing.Id))
            .ToList();
        foreach (var schedule in removable)
        {
            _schedules.Remove(schedule);
        }

        foreach (var proposedSchedule in proposed)
        {
            var matched = proposedSchedule.Id != 0
                ? _schedules.SingleOrDefault(existing => existing.Id == proposedSchedule.Id)
                : null;
            if (matched is not null)
            {
                if (matched.StartAtUtc > nowUtc)
                {
                    matched.ApplyProposedFields(proposedSchedule);
                }
            }
            else
            {
                proposedSchedule.AttachTo(this);
                _schedules.Add(proposedSchedule);
            }
        }
    }

    private void ApplyPendingItineraryItems(IEnumerable<TourItineraryItem> itineraryItems)
    {
        var items = itineraryItems?.ToArray() ?? throw new ArgumentNullException(nameof(itineraryItems));
        if (items.Length == 0) throw new ArgumentException("At least one itinerary item is required.", nameof(itineraryItems));
        if (items.Any(item => item.DayNo > DurationDays) ||
            items.GroupBy(item => (item.DayNo, item.SequenceNo)).Any(group => group.Count() > 1))
        {
            throw new ArgumentException("The itinerary ordering is invalid.", nameof(itineraryItems));
        }

        _itineraryItems.Clear();
        foreach (TourItineraryItem item in items)
        {
            item.AttachTo(this);
            _itineraryItems.Add(item);
        }
    }

    private void ReplaceDraftDestinationsCore(IEnumerable<long> destinationIds, string destinationSummary)
    {
        long[] ids = destinationIds?.ToArray() ?? throw new ArgumentNullException(nameof(destinationIds));
        if (ids.Length == 0 || ids.Length > MaxDestinations)
            throw new ArgumentException(
                $"Between 1 and {MaxDestinations} destinations are required.", nameof(destinationIds));
        if (ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Destinations must be unique valid ids.", nameof(destinationIds));
        if (string.IsNullOrWhiteSpace(destinationSummary) || destinationSummary.Trim().Length > DestinationSummaryMaxLength)
            throw new ArgumentException("A valid destination summary is required.", nameof(destinationSummary));

        DestinationSummary = destinationSummary.Trim();
        _destinations.Clear();
        for (int index = 0; index < ids.Length; index++)
        {
            _destinations.Add(TourDestination.Create(this, ids[index], index + 1));
        }
    }

    private void ApplyCancellationPolicySnapshotCore(CancellationPolicyTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!template.IsActive || template.Rules.Count == 0)
            throw new ArgumentException("An active cancellation policy with rules is required.", nameof(template));

        _cancellationPolicyRules.Clear();
        foreach (var rule in template.Rules)
        {
            _cancellationPolicyRules.Add(
                TourCancellationPolicyRule.Create(this, rule.DaysBeforeDeparture, rule.CancellationFeePercent));
        }

        CancellationPolicyTemplateId = template.Id;
    }

    private static void EnsureWholeVnd(decimal price, string parameterName)
    {
        if (price <= 0 || price != decimal.Truncate(price))
            throw new ArgumentOutOfRangeException(parameterName, "A positive whole VND amount is required.");
    }

    /// <summary>Time zone used when the operator does not choose one (Vietnam-only product).</summary>
    public const string DefaultTimeZoneId = "Asia/Ho_Chi_Minh";

    /// <summary>True when <paramref name="timeZoneId"/> is a time-zone identifier known to the host.</summary>
    public static bool IsKnownTimeZone(string? timeZoneId) =>
        !string.IsNullOrWhiteSpace(timeZoneId) &&
        timeZoneId.Trim().Length <= TimeZoneIdMaxLength &&
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId.Trim(), out _);

    private static string NormalizeTimeZoneId(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return DefaultTimeZoneId;
        if (!IsKnownTimeZone(timeZoneId))
            throw new ArgumentException("A valid IANA time-zone identifier is required.", nameof(timeZoneId));
        return timeZoneId.Trim();
    }

    private static string? NormalizeTerms(string? value, string parameterName)
    {
        string? normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (normalized?.Length > TermsMaxLength)
            throw new ArgumentException($"At most {TermsMaxLength} characters are allowed.", parameterName);
        return normalized;
    }

    private static string? NormalizePreferenceJson(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (value.Length > PreferenceJsonMaxLength)
        {
            throw new ArgumentException(
                $"At most {PreferenceJsonMaxLength} characters are allowed.", parameterName);
        }

        return value;
    }
}