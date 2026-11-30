namespace TripMate.Application.Features.Itineraries.Common;

public static class ItineraryErrorCodes
{
    public const string NotFound = "itinerary.not_found";
    public const string AccessDenied = "itinerary.access_denied";
    public const string OwnerPermissionRequired = "itinerary.owner_permission_required";
    public const string InvalidState = "itinerary.invalid_state";
    public const string VersionChanged = "itinerary.version_changed";
    public const string IdempotencyKeyRequired = "itinerary.idempotency_key_required";
    public const string IdempotencyKeyPayloadMismatch = "itinerary.idempotency_key_payload_mismatch";
    public const string ConstraintsInfeasible = "itinerary.constraints_infeasible";
    public const string NavigationInProgress = "itinerary.navigation_in_progress";
    public const string NoAlternative = "itinerary.no_alternative";

    /// <summary>Regeneration hit the CSP time limit with no heuristic plan; retryable, not infeasible.</summary>
    public const string GenerationTimedOut = "itinerary.generation_timeout";

    /// <summary>A stop the traveler chose does not fit; metadata names the stop and the reason.</summary>
    public const string StopInfeasible = "itinerary.stop_infeasible";
}