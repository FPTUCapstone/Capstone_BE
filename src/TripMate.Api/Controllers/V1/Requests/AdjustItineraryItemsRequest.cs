using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1.Requests;

/// <summary>
/// Send <see cref="Stops"/> (preferred: per-leg transport) or the legacy <see cref="OrderedVisitPoiIds"/>.
/// <see cref="RemovedStops"/> optionally says why each removed stop was removed.
/// </summary>
public sealed record AdjustItineraryItemsRequest(
    IReadOnlyCollection<long>? OrderedVisitPoiIds = null,
    IReadOnlyList<AdjustItineraryStopRequest>? Stops = null,
    IReadOnlyList<AdjustItineraryRemovedStopRequest>? RemovedStops = null,
    bool RequireCurrentVersion = false);

/// <param name="StayMinutes">Minutes to stay at this stop (15–600); omit to keep the place's usual stay.</param>
public sealed record AdjustItineraryStopRequest(
    long PoiId,
    TransportMode? TransportModeToNext = null,
    int? StayMinutes = null);

public sealed record AdjustItineraryRemovedStopRequest(long PoiId, StopRemovalReason Reason);