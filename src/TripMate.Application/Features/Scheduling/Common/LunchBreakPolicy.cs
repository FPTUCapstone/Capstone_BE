using TripMate.Domain.Constants;

namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// UC-10 5.4: a day plan that crosses noon keeps a 45-minute lunch break, a rest item without a place. The evaluator
/// places it, the invariant validator demands it at exactly <see cref="StartAt"/> and refuses any other one, and the
/// legacy optimizer hands over to the evaluator when lunch applies, so every path agrees. All times are local to the
/// plan's time zone and on the day the plan starts.
/// </summary>
public static class LunchBreakPolicy
{
    public const int DurationMinutes = 45;

    private static readonly TimeSpan WindowOpens = new(11, 0, 0);
    private static readonly TimeSpan LatestStartOfPlan = new(11, 30, 0);
    private static readonly TimeSpan WindowCloses = new(13, 30, 0);
    private static readonly TimeSpan MealWindowCloses = new(14, 0, 0);
    private static readonly TimeSpan LatestStart = new(13, 0, 0);
    private const int MaxWaitMinutes = 30;

    /// <summary>The traveler wants it, the plan starts by 11:30 and its window reaches 13:30 of the same day.</summary>
    public static bool Applies(GenerationInput input)
    {
        if (!input.LunchBreak)
        {
            return false;
        }

        var start = TimeZoneInfo.ConvertTime(input.StartAtUtc, input.TimeZone);
        if (start.TimeOfDay > LatestStartOfPlan)
        {
            return false;
        }

        var end = TimeZoneInfo.ConvertTime(input.StartAtUtc.AddMinutes(input.AvailableMinutes), input.TimeZone);
        return end.DateTime >= start.Date + WindowCloses;
    }

    /// <summary>
    /// Called after each visit: the time the lunch break starts if it must come now, otherwise null.
    /// <paramref name="readyAtUtc"/> is when the visit ends; <paramref name="nextVisitDepartureUtc"/> is when the next
    /// visit would end if the traveler went straight to it; when there is none the result is always null.
    /// <paramref name="restMinutes"/> is the free rest that is due before that visit, already counted in its end: lunch may
    /// replace it, so the traveler may also wait that much longer for the lunch window to open.
    /// </summary>
    public static DateTimeOffset? StartAt(
        GenerationInput input,
        DateTimeOffset readyAtUtc,
        DateTimeOffset? nextVisitDepartureUtc,
        int restMinutes = 0)
    {
        if (!Applies(input))
        {
            return null;
        }

        var startDate = TimeZoneInfo.ConvertTime(input.StartAtUtc, input.TimeZone).Date;
        var ready = TimeZoneInfo.ConvertTime(readyAtUtc, input.TimeZone);
        if (ready.Date != startDate || ready.TimeOfDay > LatestStart)
        {
            return null;
        }

        // Lunch is only ever between visits: the day is over after the last one and the traveler eats freely, so a
        // trailing break never turns a plan that fits into one that does not.
        if (nextVisitDepartureUtc is not { } nextDeparture)
        {
            return null;
        }

        if (ready.TimeOfDay < LatestStartOfPlan
            && nextDeparture <= LocalToUtc(startDate + LatestStart, input.TimeZone))
        {
            return null;
        }

        var windowOpensUtc = LocalToUtc(startDate + WindowOpens, input.TimeZone);
        var start = readyAtUtc > windowOpensUtc ? readyAtUtc : windowOpensUtc;
        return start - readyAtUtc > TimeSpan.FromMinutes(MaxWaitMinutes + restMinutes) ? null : start;
    }

    /// <summary>A food and drink visit that touches 11:00 to 14:00 is the traveler's own lunch.</summary>
    public static bool IsLunchMeal(GenerationCandidate candidate, DateTimeOffset arrivalUtc, TimeZoneInfo timeZone)
    {
        if (!PoiCategoryNames.IsFoodAndDrink(candidate.CategoryName))
        {
            return false;
        }

        var arrival = TimeZoneInfo.ConvertTime(arrivalUtc, timeZone).DateTime;
        var departure = arrival.AddMinutes(candidate.VisitDurationMinutes);
        return arrival < arrival.Date + MealWindowCloses && departure > arrival.Date + WindowOpens;
    }

    private static DateTimeOffset LocalToUtc(DateTime local, TimeZoneInfo timeZone) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), timeZone);
}