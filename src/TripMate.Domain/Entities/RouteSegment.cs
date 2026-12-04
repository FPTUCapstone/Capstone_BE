using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>Stored route metrics. Guidance and preview geometry belong to the map provider (BR-35).</summary>
public sealed class RouteSegment : BaseEntity
{
    public const int NoteMaxLength = 2_000;
    public const decimal MaximumDistanceKm = 9_999.99m;
    private RouteSegment() { }

    public long FromPoiId { get; private set; }
    public PointOfInterest FromPoi { get; private set; } = null!;
    public long ToPoiId { get; private set; }
    public PointOfInterest ToPoi { get; private set; } = null!;
    public decimal DistanceKm { get; private set; }
    public int EstimatedDurationMinutes { get; private set; }
    public TransportMode TransportMode { get; private set; }
    public RouteStatus Status { get; private set; }
    public string? RouteNote { get; private set; }
    public bool RequiresReview { get; private set; }
    public DateTimeOffset? ReviewFlaggedAtUtc { get; private set; }
    public string? ReviewFlagReason { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public long? CreatedById { get; private set; }
    public Guid? IdempotencyKey { get; private set; }

    public void DeactivateForEndpointReview(DateTimeOffset now, string? reason)
    {
        Status = RouteStatus.Inactive;
        RequiresReview = true;
        ReviewFlaggedAtUtc = now.ToUniversalTime();
        ReviewFlagReason = string.IsNullOrWhiteSpace(reason) ? "Endpoint point of interest deactivated." : reason.Trim();
    }

    /// <summary>Applies a Staff edit (UC-55). Only a changed endpoint must be Active; an Active route may not keep an inactive endpoint.</summary>
    public void Update(PointOfInterest from, PointOfInterest to, decimal distanceKm,
        int estimatedDurationMinutes, TransportMode transportMode, string? routeNote)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (from.Id <= 0 || to.Id <= 0 || from.Id == to.Id)
            throw new ArgumentException("Routes must connect two distinct points of interest.");
        if ((from.Id != FromPoiId && from.Status != PointOfInterestStatus.Active)
            || (to.Id != ToPoiId && to.Status != PointOfInterestStatus.Active))
            throw new ArgumentException("A changed endpoint must be an Active point of interest.");
        if (Status == RouteStatus.Active
            && (from.Status != PointOfInterestStatus.Active || to.Status != PointOfInterestStatus.Active))
            throw new ArgumentException("An Active route must connect Active points of interest.");
        ValidateMetrics(distanceKm, estimatedDurationMinutes, transportMode, routeNote);
        FromPoi = from;
        FromPoiId = from.Id;
        ToPoi = to;
        ToPoiId = to.Id;
        DistanceKm = distanceKm;
        EstimatedDurationMinutes = estimatedDurationMinutes;
        TransportMode = transportMode;
        RouteNote = string.IsNullOrWhiteSpace(routeNote) ? null : routeNote.Trim();
        if (from.Status == PointOfInterestStatus.Active && to.Status == PointOfInterestStatus.Active)
            ClearReviewFlag();
    }

    public void Deactivate()
    {
        if (Status == RouteStatus.Inactive) throw new InvalidOperationException("The route is already Inactive.");
        Status = RouteStatus.Inactive;
    }

    /// <summary>Reactivates the route; both loaded endpoint navigations must be Active.</summary>
    public void Activate()
    {
        if (Status == RouteStatus.Active) throw new InvalidOperationException("The route is already Active.");
        if (FromPoi.Status != PointOfInterestStatus.Active || ToPoi.Status != PointOfInterestStatus.Active)
            throw new ArgumentException("An Active route must connect Active points of interest.");
        Status = RouteStatus.Active;
        ClearReviewFlag();
    }

    private void ClearReviewFlag()
    {
        RequiresReview = false;
        ReviewFlaggedAtUtc = null;
        ReviewFlagReason = null;
    }

    private static void ValidateMetrics(decimal distanceKm, int estimatedDurationMinutes,
        TransportMode transportMode, string? routeNote)
    {
        if (distanceKm <= 0 || distanceKm > MaximumDistanceKm || decimal.Round(distanceKm, 2) != distanceKm)
            throw new ArgumentOutOfRangeException(nameof(distanceKm));
        if (estimatedDurationMinutes <= 0) throw new ArgumentOutOfRangeException(nameof(estimatedDurationMinutes));
        if (!Enum.IsDefined(transportMode)) throw new ArgumentOutOfRangeException(nameof(transportMode));
        if (routeNote?.Trim().Length > NoteMaxLength) throw new ArgumentException("Route note exceeds storage limit.", nameof(routeNote));
    }

    public static RouteSegment Create(PointOfInterest from, PointOfInterest to,
        decimal distanceKm, int estimatedDurationMinutes, TransportMode transportMode,
        string? routeNote, long createdById, Guid idempotencyKey, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (from.Id <= 0 || to.Id <= 0 || from.Id == to.Id
            || from.Status != PointOfInterestStatus.Active || to.Status != PointOfInterestStatus.Active)
            throw new ArgumentException("Routes must connect distinct Active points of interest.");
        ValidateMetrics(distanceKm, estimatedDurationMinutes, transportMode, routeNote);
        if (createdById <= 0) throw new ArgumentOutOfRangeException(nameof(createdById));
        if (idempotencyKey == Guid.Empty) throw new ArgumentException("An operation identifier is required.", nameof(idempotencyKey));
        return new RouteSegment
        {
            FromPoi = from,
            FromPoiId = from.Id,
            ToPoi = to,
            ToPoiId = to.Id,
            DistanceKm = distanceKm,
            EstimatedDurationMinutes = estimatedDurationMinutes,
            TransportMode = transportMode,
            Status = RouteStatus.Active,
            RouteNote = string.IsNullOrWhiteSpace(routeNote) ? null : routeNote.Trim(),
            CreatedById = createdById,
            IdempotencyKey = idempotencyKey,
            CreatedAtUtc = now.ToUniversalTime(),
        };
    }
}