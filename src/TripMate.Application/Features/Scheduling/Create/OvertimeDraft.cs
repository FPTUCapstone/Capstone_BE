using System.Numerics;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp.Objectives;

namespace TripMate.Application.Features.Scheduling.Create;

/// <summary>
/// UC-10 draft overflow (5.1): when the chosen places do not fit the window only because of time, plans them alone
/// with the window stretched to midnight of the starting day, so that the traveler sees a draft and adjusts it. When
/// even midnight is too early the fewest places are left out (they stay chosen and are reported as unplaced). Any
/// other reason (no route, closed all day, budget) keeps the request infeasible.
/// </summary>
internal static class OvertimeDraft
{
    internal sealed record Outcome(GeneratedItineraryPlan Plan, IReadOnlyList<long> UnplacedPoiIds);

    /// <param name="input">The request as generated; its mandatory places are the traveler's choices.</param>
    public static async Task<Outcome?> TryPlanAsync(
        GenerationInput input,
        IRouteDurationProvider routing,
        SchedulingGenerationOptions options,
        CancellationToken cancellationToken,
        long? primaryPoiId = null)
    {
        var chosenIds = input.MandatoryPoiIds.Distinct().ToArray();
        var chosen = Keep(input, chosenIds);
        if (chosenIds.Length == 0 || chosen.Candidates.Count != chosenIds.Length)
        {
            return null;
        }

        // Budget is not a matter of time: more hours never make the places cheaper. Unknown prices are not counted.
        if (input.BudgetVnd is { } budget
            && chosen.Candidates.Sum(candidate => candidate.EstimatedVisitCost ?? 0m) > budget)
        {
            return null;
        }

        var window = Math.Max(
            input.AvailableMinutes,
            SpareTimeFill.MinutesUntilMidnight(input.StartAtUtc, input.TimeZone));
        var relaxed = chosen with { AvailableMinutes = window };

        // One routing call answers every trial below.
        RoutePoint[] points = [relaxed.Start, .. relaxed.Candidates.Select(candidate => candidate.Location), relaxed.End];
        var matrix = await routing.GetMatrixAsync(points, relaxed.TransportMode, cancellationToken);
        var trialRouting = new SubsetRouteDurationProvider(points, matrix);
        var generation = ItineraryGenerationService.ForTrialRuns(trialRouting, options);
        if (!await OnlyTimeIsMissingAsync(generation, trialRouting, matrix, relaxed, options, cancellationToken))
        {
            return null;
        }

        if (await TryPlanAsync(generation, relaxed, cancellationToken) is { } plan)
        {
            return new Outcome(plan, []);
        }

        // The fewest places to leave out, never all of them; among equals the one that is back earliest, as the
        // preview's "drop places" option orders them. Keep the traveler's primary exploration place whenever any
        // subset containing it fits before midnight; only drop it if even keeping it alone cannot fit.
        var primaryId = primaryPoiId is { } primary && chosenIds.Contains(primary) ? primary : (long?)null;
        if (primaryId is { } requiredPrimary
            && await TryDropPlacesAsync(generation, relaxed, chosenIds, requiredPrimary, cancellationToken) is { } keepingPrimary)
        {
            return keepingPrimary;
        }

        return await TryDropPlacesAsync(generation, relaxed, chosenIds, requiredPrimaryId: null, cancellationToken);
    }

    private static async Task<Outcome?> TryDropPlacesAsync(
        ItineraryGenerationService generation,
        GenerationInput relaxed,
        long[] chosenIds,
        long? requiredPrimaryId,
        CancellationToken cancellationToken)
    {
        for (var count = 1; count < chosenIds.Length; count++)
        {
            Outcome? best = null;
            for (var mask = 1; mask < 1 << chosenIds.Length; mask++)
            {
                if (BitOperations.PopCount((uint)mask) != count)
                {
                    continue;
                }

                var dropped = chosenIds.Where((_, index) => (mask & (1 << index)) != 0).ToArray();
                if (requiredPrimaryId is { } primary && dropped.Contains(primary))
                {
                    continue;
                }

                var trial = Keep(relaxed, chosenIds.Except(dropped).ToArray());
                if (await TryPlanAsync(generation, trial, cancellationToken) is { } trialPlan
                    && (best is null || trialPlan.EndAtUtc < best.Plan.EndAtUtc))
                {
                    best = new Outcome(trialPlan, dropped);
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        return null;
    }

    /// <summary>
    /// QA 2026-12-18 (BUG-08): a draft can be late only because a place opens late (a night market), with empty hours
    /// before it. When the traveler would wait an hour or more for an opening, the day is planned once more with the
    /// suggested places, inside the time the draft already takes: the traveler is never back later.
    /// </summary>
    public static async Task<GeneratedItineraryPlan> FillWaitsAsync(
        Outcome draft,
        GenerationInput input,
        WeightedRequestInputs? weighted,
        IRouteDurationProvider routing,
        SchedulingGenerationOptions options,
        CancellationToken cancellationToken)
    {
        if (LongestWaitMinutes(draft.Plan, input) < SpareTimeFill.MinSpareMinutes)
        {
            return draft.Plan;
        }

        var filled = await new ItineraryGenerationService(routing, options).GenerateAsync(
            input with
            {
                AvailableMinutes = draft.Plan.TotalDurationMinutes,
                MandatoryPoiIds = input.MandatoryPoiIds.Except(draft.UnplacedPoiIds).ToArray(),
                Candidates = input.Candidates.Where(candidate => !draft.UnplacedPoiIds.Contains(candidate.Id)).ToArray(),
            },
            weighted,
            cancellationToken);
        return filled.IsSuccess ? filled.Value : draft.Plan;
    }

    /// <summary>The longest time between reaching a stop and starting it, buffer included.</summary>
    private static int LongestWaitMinutes(GeneratedItineraryPlan plan, GenerationInput input)
    {
        var longest = 0d;
        var readyAt = input.StartAtUtc.AddMinutes(plan.InitialLeg?.DurationMinutes ?? 0);
        foreach (var item in plan.Items.OrderBy(item => item.SequenceNo))
        {
            longest = Math.Max(longest, (item.PlannedArrivalUtc - readyAt).TotalMinutes);
            readyAt = item.PlannedDepartureUtc.AddMinutes(item.TravelDurationToNextMinutes ?? 0);
        }

        return (int)longest;
    }

    /// <summary>
    /// True when every chosen place on its own either fits before midnight or misses only the time: it is reachable,
    /// open that day and arrives before it closes once the trip starts early enough.
    /// </summary>
    private static async Task<bool> OnlyTimeIsMissingAsync(
        ItineraryGenerationService generation,
        IRouteDurationProvider trialRouting,
        RouteDurationMatrix matrix,
        GenerationInput relaxed,
        SchedulingGenerationOptions options,
        CancellationToken cancellationToken)
    {
        var diagnosis = new FixedOrderDiagnosis(trialRouting, options.ForTrialRuns(), allowShorterVisits: false);
        var end = matrix.PointCount - 1;
        var matrixIndex = 0;
        foreach (var place in relaxed.Candidates)
        {
            matrixIndex++;
            if (!matrix.IsReachable(0, matrixIndex) || !matrix.IsReachable(matrixIndex, end) || !matrix.IsReachable(0, end))
            {
                return false;
            }

            var alone = Keep(relaxed, [place.Id]);
            if (await TryPlanAsync(generation, alone, cancellationToken) is not null)
            {
                continue;
            }

            var why = await diagnosis.ExplainAsync(alone, [place.Id], cancellationToken);
            var timeOnly = why is { Reason: StopInfeasibilityReasons.ExceedsEndTime }
                // Closed by the time the traveler gets there (it has hours that day): a matter of time too.
                or { Reason: StopInfeasibilityReasons.ClosedAtArrival, ClosesAt: not null };
            if (!timeOnly)
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<GeneratedItineraryPlan?> TryPlanAsync(
        ItineraryGenerationService generation,
        GenerationInput trial,
        CancellationToken cancellationToken)
    {
        var result = await generation.GenerateAsync(trial, cancellationToken);
        return result.IsSuccess ? result.Value : null;
    }

    private static GenerationInput Keep(GenerationInput input, IReadOnlyList<long> poiIds) => input with
    {
        Candidates = input.Candidates.Where(candidate => poiIds.Contains(candidate.Id)).ToArray(),
        MandatoryPoiIds = poiIds.ToArray(),
    };
}