namespace TripMate.Application.Features.Scheduling.Preview;

/// <summary>The ways to make chosen places fit, in the order they are offered.</summary>
public enum PlanOptionKind
{
    ShorterVisits,
    EndLater,
    StartEarlier,
    DropPlaces,
    IncreaseBudget,

    /// <summary>The same window length, started later: the chosen places open after the start (UC-10 D5).</summary>
    StartLater,
}

public sealed record ShortenedVisit(long PoiId, int FromMinutes, int ToMinutes);

/// <summary>
/// A change a solver run accepted. The traveler creates the trip with <paramref name="StartAtUtc"/>,
/// <paramref name="AvailableMinutes"/>, <paramref name="MandatoryPoiIds"/>, <paramref name="AllowShorterVisits"/> and
/// <paramref name="BudgetVnd"/> as they are; the rest is for display. <paramref name="EndAtUtc"/> is when the trial plan
/// is back, which can be before the window of <paramref name="AvailableMinutes"/> closes.
/// </summary>
public sealed record PlanOption(
    PlanOptionKind Kind,
    DateTimeOffset StartAtUtc,
    int AvailableMinutes,
    IReadOnlyList<long> MandatoryPoiIds,
    bool AllowShorterVisits,
    decimal? BudgetVnd,
    DateTimeOffset EndAtUtc,
    IReadOnlyList<ShortenedVisit> ShortenedVisits,
    IReadOnlyList<long> DroppedPoiIds);

/// <summary>
/// A chosen place that does not fit even on its own with the longest window. <paramref name="Reason"/> is one of
/// <see cref="Itineraries.Common.StopInfeasibilityReasons"/>. <paramref name="OpenDays"/> lists the days it opens
/// (0 = Sunday) when it is closed that day, otherwise null (UC-10 D5).
/// </summary>
public sealed record BlockedPlace(
    long PoiId,
    string PoiName,
    string Reason,
    TimeOnly? ClosesAt,
    IReadOnlyList<int>? OpenDays = null);

/// <summary>
/// <paramref name="RequiredMinutes"/> is the window all the chosen places need, rounded up to a quarter hour. It is null
/// when they already fit, and when more time alone does not make them fit.
/// </summary>
public sealed record PlanFeasibility(
    bool Feasible,
    int? RequiredMinutes,
    IReadOnlyList<PlanOption> Options,
    IReadOnlyList<BlockedPlace> BlockedPlaces);