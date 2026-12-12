using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.Common;

/// <summary>
/// The wording travelers read for any stop. A visit of a plan in fixed order (an edit, for example) is labelled by the
/// solver with an English code that the invariant validator pins, and Web and Mobile show the reason as-is when the
/// stop has no explanation. Translated when a plan is saved and when it is returned, so rows saved before read right
/// too. Any other reason is already meant for travelers and is returned unchanged.
/// </summary>
public static class StopReasons
{
    private const string MandatoryVisitCode = "Mandatory location";

    private const string SuggestedVisitCode = "Suggested nearby location";

    public static string? ForTraveler(ItineraryItemKind kind, string? reason) =>
        kind == ItineraryItemKind.Rest
            ? RestStopReasons.ForTraveler(kind, reason)
            : reason switch
            {
                MandatoryVisitCode => PersonalizedVisitReasons.SelectedByTraveler,
                SuggestedVisitCode => PersonalizedVisitReasons.FitsTrip,
                _ => reason,
            };
}