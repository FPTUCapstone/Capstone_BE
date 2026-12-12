using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

public class ItineraryItem : BaseEntity
{
    public const int RecommendationReasonMaxLength = 500;

    public const int FriendlyExplanationMaxLength = 500;

    // Column planning.ItineraryItems.status CHECK values (UC-59 reads rows persisted by
    // external flows, so the status is an observed value, not an enforced state machine).
    public const string StatusPlanned = "Planned";
    public const string StatusVisited = "Visited";
    public const string StatusSkipped = "Skipped";

    private ItineraryItem()
    {
    }

    public long ItineraryId { get; private set; }

    public Itinerary Itinerary { get; private set; } = null!;

    public long? PointOfInterestId { get; private set; }

    public PointOfInterest? PointOfInterest { get; private set; }

    public int SequenceNo { get; private set; }

    public ItineraryItemKind Kind { get; private set; }

    // Nullable to match the schema; the write-path factory still requires both values.
    public DateTimeOffset? PlannedArrivalUtc { get; private set; }

    public DateTimeOffset? PlannedDepartureUtc { get; private set; }

    public string Status { get; private set; } = StatusPlanned;

    public int StayDurationMinutes { get; private set; }

    public int? TravelDurationToNextMinutes { get; private set; }

    public int? TravelDistanceToNextMeters { get; private set; }

    public TransportMode? TransportModeToNext { get; private set; }

    public bool IsMandatory { get; private set; }

    public decimal? EstimatedCost { get; private set; }

    public string? RecommendationReason { get; private set; }

    public string? FriendlyExplanation { get; private set; }

    /// <summary>The Traveler typed <see cref="StayDurationMinutes"/> for this stop; it is never shortened.</summary>
    public bool IsStayCustom { get; private set; }

    /// <summary>The system added this place to fill spare time (shown as "New" on a draft).</summary>
    public bool AddedByFill { get; private set; }

    /// <summary>Records how this stop came to be in the plan (UC-10 draft overflow).</summary>
    public void MarkOrigin(bool isStayCustom, bool addedByFill)
    {
        IsStayCustom = isStayCustom;
        AddedByFill = addedByFill;
    }

    public static ItineraryItem CreateVisit(
        int sequenceNo,
        long pointOfInterestId,
        DateTimeOffset plannedArrivalUtc,
        DateTimeOffset plannedDepartureUtc,
        bool isMandatory,
        decimal? estimatedCost,
        string? recommendationReason,
        int? travelDurationToNextMinutes = null,
        int? travelDistanceToNextMeters = null,
        TransportMode? transportModeToNext = null)
    {
        if (pointOfInterestId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pointOfInterestId));
        }

        if (estimatedCost < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(estimatedCost));
        }

        return Create(
            sequenceNo,
            ItineraryItemKind.Visit,
            pointOfInterestId,
            plannedArrivalUtc,
            plannedDepartureUtc,
            isMandatory,
            estimatedCost,
            recommendationReason,
            travelDurationToNextMinutes,
            travelDistanceToNextMeters,
            transportModeToNext);
    }

    public static ItineraryItem CreateRest(
        int sequenceNo,
        DateTimeOffset plannedArrivalUtc,
        DateTimeOffset plannedDepartureUtc,
        string recommendationReason,
        int? travelDurationToNextMinutes = null,
        int? travelDistanceToNextMeters = null,
        TransportMode? transportModeToNext = null) =>
        CreateRest(
            sequenceNo,
            null,
            plannedArrivalUtc,
            plannedDepartureUtc,
            recommendationReason,
            travelDurationToNextMinutes,
            travelDistanceToNextMeters,
            transportModeToNext);

    public static ItineraryItem CreateRest(
        int sequenceNo,
        long? pointOfInterestId,
        DateTimeOffset plannedArrivalUtc,
        DateTimeOffset plannedDepartureUtc,
        string recommendationReason,
        int? travelDurationToNextMinutes = null,
        int? travelDistanceToNextMeters = null,
        TransportMode? transportModeToNext = null)
    {
        if (pointOfInterestId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pointOfInterestId));
        }

        return Create(
            sequenceNo,
            ItineraryItemKind.Rest,
            pointOfInterestId,
            plannedArrivalUtc,
            plannedDepartureUtc,
            false,
            null,
            recommendationReason,
            travelDurationToNextMinutes,
            travelDistanceToNextMeters,
            transportModeToNext);
    }

    /// <summary>
    /// A new, unattached row with the same planning data, used to carry a visited or skipped stop into the next
    /// itinerary version (UC-15). The source row is not changed.
    /// </summary>
    public ItineraryItem CopyForVersion() => new()
    {
        SequenceNo = SequenceNo,
        Kind = Kind,
        PointOfInterestId = PointOfInterestId,
        PlannedArrivalUtc = PlannedArrivalUtc,
        PlannedDepartureUtc = PlannedDepartureUtc,
        Status = Status,
        StayDurationMinutes = StayDurationMinutes,
        TravelDurationToNextMinutes = TravelDurationToNextMinutes,
        TravelDistanceToNextMeters = TravelDistanceToNextMeters,
        TransportModeToNext = TransportModeToNext,
        IsMandatory = IsMandatory,
        EstimatedCost = EstimatedCost,
        RecommendationReason = RecommendationReason,
        FriendlyExplanation = FriendlyExplanation,
        IsStayCustom = IsStayCustom,
        AddedByFill = AddedByFill,
    };

    internal void AttachTo(Itinerary itinerary)
    {
        Itinerary = itinerary ?? throw new ArgumentNullException(nameof(itinerary));
    }

    public void AttachFriendlyExplanation(string? text)
    {
        var normalized = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (normalized?.Length > FriendlyExplanationMaxLength)
        {
            throw new ArgumentException(
                $"Friendly explanation cannot exceed {FriendlyExplanationMaxLength} characters.",
                nameof(text));
        }

        FriendlyExplanation = normalized;
    }

    private static ItineraryItem Create(
        int sequenceNo,
        ItineraryItemKind kind,
        long? pointOfInterestId,
        DateTimeOffset plannedArrivalUtc,
        DateTimeOffset plannedDepartureUtc,
        bool isMandatory,
        decimal? estimatedCost,
        string? recommendationReason,
        int? travelDurationToNextMinutes,
        int? travelDistanceToNextMeters,
        TransportMode? transportModeToNext)
    {
        if (sequenceNo <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequenceNo));
        }

        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if (plannedDepartureUtc <= plannedArrivalUtc)
        {
            throw new ArgumentException(
                "A planned departure must be after planned arrival.",
                nameof(plannedDepartureUtc));
        }

        if (kind == ItineraryItemKind.Visit && !pointOfInterestId.HasValue)
        {
            throw new ArgumentException("A visit requires a point of interest.", nameof(pointOfInterestId));
        }

        if (kind == ItineraryItemKind.Rest && isMandatory)
        {
            throw new ArgumentException("A rest item cannot be mandatory.");
        }

        if (travelDurationToNextMinutes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(travelDurationToNextMinutes));
        }

        if (travelDistanceToNextMeters < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(travelDistanceToNextMeters));
        }

        if (transportModeToNext.HasValue && !Enum.IsDefined(transportModeToNext.Value))
        {
            throw new ArgumentOutOfRangeException(nameof(transportModeToNext));
        }

        var normalizedReason = NormalizeOptional(recommendationReason);
        var duration = checked((int)(plannedDepartureUtc - plannedArrivalUtc).TotalMinutes);

        return new ItineraryItem
        {
            SequenceNo = sequenceNo,
            Kind = kind,
            PointOfInterestId = pointOfInterestId,
            PlannedArrivalUtc = plannedArrivalUtc,
            PlannedDepartureUtc = plannedDepartureUtc,
            StayDurationMinutes = duration,
            IsMandatory = isMandatory,
            EstimatedCost = estimatedCost,
            RecommendationReason = normalizedReason,
            TravelDurationToNextMinutes = travelDurationToNextMinutes,
            TravelDistanceToNextMeters = travelDistanceToNextMeters,
            TransportModeToNext = transportModeToNext,
        };
    }

    private static string? NormalizeOptional(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > RecommendationReasonMaxLength)
        {
            throw new ArgumentException(
                $"Recommendation reason cannot exceed {RecommendationReasonMaxLength} characters.",
                nameof(value));
        }

        return normalized;
    }
}