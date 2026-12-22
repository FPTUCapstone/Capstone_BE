using System.Numerics;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Scheduling.Preview;

/// <summary>
/// Works out whether the chosen places fit and, if not, which changes really make them fit. Every offer comes from a
/// successful run of the generation service on exactly the values it carries. The routing provider is asked once.
/// </summary>
public sealed class PlanFeasibilityAnalyzer(
    IRouteDurationProvider routing,
    SchedulingGenerationOptions options,
    DateTimeOffset nowUtc)
{
    private const int ReturnStepMinutes = 15;
    private const int StartStepMinutes = 30;
    private const int MaxDropOptions = 3;

    /// <summary>
    /// An earlier start must still lie this far ahead of now, so that it has not passed by the time the traveler taps it.
    /// </summary>
    private static readonly TimeSpan StartEarlierMargin = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan EarliestStart = new(5, 0, 0);
    private static readonly TimeSpan LatestReturn = new(23, 59, 0);

    /// <param name="chosenOnly">The trip with the chosen places as its only candidates, all of them mandatory.</param>
    public async Task<PlanFeasibility> AnalyzeAsync(
        GenerationInput chosenOnly,
        CancellationToken ct,
        long? primaryPoiId = null)
    {
        if (chosenOnly.MandatoryPoiIds.Count == 0)
        {
            return new PlanFeasibility(true, null, [], []);
        }

        // The same points, in the same order, as ItineraryGenerationService asks for.
        RoutePoint[] points =
            [chosenOnly.Start, .. chosenOnly.Candidates.Select(candidate => candidate.Location), chosenOnly.End];
        var matrix = await routing.GetMatrixAsync(points, chosenOnly.TransportMode, ct);
        var trialRouting = new SubsetRouteDurationProvider(points, matrix);
        var generation = ItineraryGenerationService.ForTrialRuns(trialRouting, options);
        if (await TryPlanAsync(generation, chosenOnly, ct) is not null)
        {
            return new PlanFeasibility(true, null, [], []);
        }

        // "Return later" stays within 16 hours and the starting day. A request that already runs past midnight keeps
        // its own window here, so that it is not judged by a shorter one.
        var latestWindow = Math.Min(SchedulingRequest.MaxNewTripMinutes, MinutesUntilLatestReturn(chosenOnly));
        var relaxed = chosenOnly with { AvailableMinutes = Math.Max(chosenOnly.AvailableMinutes, latestWindow) };
        var relaxedPlan = await TryPlanAsync(generation, relaxed, ct);
        int? requiredMinutes = relaxedPlan is null
            ? null
            : RoundUpToStep((relaxedPlan.EndAtUtc - chosenOnly.StartAtUtc).TotalMinutes);
        // Places that fit all together are not looked at one by one.
        var blocked = relaxedPlan is null
            ? await FindBlockedAsync(generation, trialRouting, matrix, relaxed, ct)
            : [];

        var offers = new List<PlanOption>();
        if (await TryShorterVisitsAsync(generation, trialRouting, chosenOnly, ct) is { } shorter)
        {
            offers.Add(shorter);
        }

        if (relaxedPlan is not null
            && await TryEndLaterAsync(generation, chosenOnly, relaxedPlan, latestWindow, ct) is { } later)
        {
            offers.Add(later);
        }

        if (await TryStartEarlierAsync(generation, chosenOnly, ct) is { } earlier)
        {
            offers.Add(earlier);
        }

        if (await TryStartLaterAsync(generation, chosenOnly, ct) is { } startLater)
        {
            offers.Add(startLater);
        }

        offers.AddRange(await TryDropPlacesAsync(generation, chosenOnly, primaryPoiId, ct));
        if (await TryIncreaseBudgetAsync(generation, chosenOnly, ct) is { } budget)
        {
            offers.Add(budget);
        }

        return new PlanFeasibility(false, requiredMinutes, offers, blocked);
    }

    private async Task<PlanOption?> TryShorterVisitsAsync(
        ItineraryGenerationService generation,
        IRouteDurationProvider trialRouting,
        GenerationInput chosenOnly,
        CancellationToken ct)
    {
        var fitted = await ShorterVisitFitter.TryFitAsync(chosenOnly, trialRouting, options, ct);
        if (fitted is null || await TryPlanAsync(generation, fitted, ct) is not { } plan)
        {
            return null;
        }

        var shortened = chosenOnly.Candidates
            .Join(
                fitted.Candidates,
                before => before.Id,
                after => after.Id,
                (before, after) => new ShortenedVisit(before.Id, before.VisitDurationMinutes, after.VisitDurationMinutes))
            .Where(visit => visit.ToMinutes < visit.FromMinutes)
            .ToArray();
        return Offer(PlanOptionKind.ShorterVisits, fitted, plan) with
        {
            AllowShorterVisits = true,
            ShortenedVisits = shortened,
        };
    }

    /// <summary>The return time of the relaxed plan, on the next quarter hour that a run accepts.</summary>
    private static async Task<PlanOption?> TryEndLaterAsync(
        ItineraryGenerationService generation,
        GenerationInput chosenOnly,
        GeneratedItineraryPlan relaxedPlan,
        int latestWindow,
        CancellationToken ct)
    {
        var localReturn = TimeZoneInfo.ConvertTime(relaxedPlan.EndAtUtc, chosenOnly.TimeZone);
        var stepTicks = TimeSpan.FromMinutes(ReturnStepMinutes).Ticks;
        var roundedReturn = relaxedPlan.EndAtUtc.AddTicks((stepTicks - (localReturn.Ticks % stepTicks)) % stepTicks);
        for (var minutes = (int)Math.Ceiling((roundedReturn - chosenOnly.StartAtUtc).TotalMinutes);
             ;
             minutes += ReturnStepMinutes)
        {
            var window = Math.Min(minutes, latestWindow);
            if (window > chosenOnly.AvailableMinutes)
            {
                var trial = chosenOnly with { AvailableMinutes = window };
                if (await TryPlanAsync(generation, trial, ct) is { } plan)
                {
                    return Offer(PlanOptionKind.EndLater, trial, plan);
                }
            }

            if (minutes >= latestWindow)
            {
                return null;
            }
        }
    }

    /// <summary>The same return time with the latest earlier start that works, never before 05:00 or 15 minutes from now.</summary>
    private async Task<PlanOption?> TryStartEarlierAsync(
        ItineraryGenerationService generation,
        GenerationInput chosenOnly,
        CancellationToken ct)
    {
        var localDate = TimeZoneInfo.ConvertTime(chosenOnly.StartAtUtc, chosenOnly.TimeZone).Date;
        DateTimeOffset earliest = TimeZoneInfo.ConvertTimeToUtc(localDate + EarliestStart, chosenOnly.TimeZone);
        for (var shift = StartStepMinutes; ; shift += StartStepMinutes)
        {
            var trial = chosenOnly with
            {
                StartAtUtc = chosenOnly.StartAtUtc.AddMinutes(-shift),
                AvailableMinutes = chosenOnly.AvailableMinutes + shift,
            };
            if (trial.StartAtUtc < earliest
                || trial.StartAtUtc < nowUtc + StartEarlierMargin
                || trial.AvailableMinutes > SchedulingRequest.MaxNewTripMinutes)
            {
                return null;
            }

            if (await TryPlanAsync(generation, trial, ct) is { } plan)
            {
                return Offer(PlanOptionKind.StartEarlier, trial, plan);
            }
        }
    }

    /// <summary>
    /// The same window length with the earliest later start that works, in 30-minute steps, back by 23:59 of the same day
    /// (UC-10 D5). Only tried when a chosen place opens after the start, and never past the last of those openings: once
    /// every place is open, starting later cannot help.
    /// </summary>
    private static async Task<PlanOption?> TryStartLaterAsync(
        ItineraryGenerationService generation,
        GenerationInput chosenOnly,
        CancellationToken ct)
    {
        var localStart = TimeZoneInfo.ConvertTime(chosenOnly.StartAtUtc, chosenOnly.TimeZone);
        var latestOpening = chosenOnly.Candidates
            .Select(candidate => GenerationOpeningSchedule.IntervalsOn(candidate, localStart.Date))
            .Where(intervals => intervals.Count > 0)
            .Select(intervals => (TimeSpan?)intervals[0].Open.ToTimeSpan())
            .Max();
        if (latestOpening is not { } opening || opening <= localStart.TimeOfDay)
        {
            return null;
        }

        var minutesUntilOpening = (opening - localStart.TimeOfDay).TotalMinutes;
        var latestWindowEnd = MinutesUntilLatestReturn(chosenOnly);
        for (var shift = StartStepMinutes;
             shift - StartStepMinutes < minutesUntilOpening && shift + chosenOnly.AvailableMinutes <= latestWindowEnd;
             shift += StartStepMinutes)
        {
            var trial = chosenOnly with { StartAtUtc = chosenOnly.StartAtUtc.AddMinutes(shift) };
            if (await TryPlanAsync(generation, trial, ct) is { } plan)
            {
                return Offer(PlanOptionKind.StartLater, trial, plan);
            }
        }

        return null;
    }

    /// <summary>
    /// The fewest places to drop, never all of them, keeping the traveler's primary exploration place first and
    /// otherwise the choices that are back earliest. Six places mean at most 62 runs.
    /// </summary>
    private static async Task<IReadOnlyList<PlanOption>> TryDropPlacesAsync(
        ItineraryGenerationService generation,
        GenerationInput chosenOnly,
        long? primaryPoiId,
        CancellationToken ct)
    {
        var chosenIds = chosenOnly.MandatoryPoiIds.ToArray();
        var primaryId = primaryPoiId is { } primary && chosenIds.Contains(primary)
            ? primary
            : (long?)null;

        for (var count = 1; count < chosenIds.Length; count++)
        {
            var fitting = new List<PlanOption>();
            for (var mask = 1; mask < 1 << chosenIds.Length; mask++)
            {
                if (BitOperations.PopCount((uint)mask) != count)
                {
                    continue;
                }

                var dropped = chosenIds.Where((_, index) => (mask & (1 << index)) != 0).ToArray();
                var trial = Keep(chosenOnly, chosenIds.Except(dropped).ToArray());
                if (await TryPlanAsync(generation, trial, ct) is { } plan)
                {
                    fitting.Add(Offer(PlanOptionKind.DropPlaces, trial, plan) with { DroppedPoiIds = dropped });
                }
            }

            if (fitting.Count == 0)
            {
                continue;
            }

            var ordered = primaryId is { } requiredPrimary
                ? fitting
                    .OrderBy(offer => offer.DroppedPoiIds.Contains(requiredPrimary))
                    .ThenBy(offer => offer.EndAtUtc)
                    .ToList()
                : fitting.OrderBy(offer => offer.EndAtUtc).ToList();

            // If dropping only `count` places never keeps the primary exploration POI (e.g. a 5-hour anchor like
            // Bà Nà Hills), also offer the fewest-drops option that keeps it so the traveler is not forced to drop it.
            if (primaryId is { } anchorId && ordered.All(offer => offer.DroppedPoiIds.Contains(anchorId)))
            {
                var keepAnchor = await FindBestKeepingPrimaryAsync(generation, chosenOnly, chosenIds, anchorId, count + 1, ct);
                if (keepAnchor is not null)
                {
                    ordered.Insert(0, keepAnchor);
                }
            }

            return ordered.Take(MaxDropOptions).ToArray();
        }

        return [];
    }

    private static async Task<PlanOption?> FindBestKeepingPrimaryAsync(
        ItineraryGenerationService generation,
        GenerationInput chosenOnly,
        long[] chosenIds,
        long primaryId,
        int startCount,
        CancellationToken ct)
    {
        for (var count = startCount; count < chosenIds.Length; count++)
        {
            PlanOption? best = null;
            for (var mask = 1; mask < 1 << chosenIds.Length; mask++)
            {
                if (BitOperations.PopCount((uint)mask) != count)
                {
                    continue;
                }

                var dropped = chosenIds.Where((_, index) => (mask & (1 << index)) != 0).ToArray();
                if (dropped.Contains(primaryId))
                {
                    continue;
                }

                var trial = Keep(chosenOnly, chosenIds.Except(dropped).ToArray());
                if (await TryPlanAsync(generation, trial, ct) is { } plan
                    && (best is null || plan.EndAtUtc < best.EndAtUtc))
                {
                    best = Offer(PlanOptionKind.DropPlaces, trial, plan) with { DroppedPoiIds = dropped };
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        return null;
    }

    /// <summary>The total known cost of the places as the budget; a place of unknown cost is not counted (UC-10 D4).</summary>
    private static async Task<PlanOption?> TryIncreaseBudgetAsync(
        ItineraryGenerationService generation,
        GenerationInput chosenOnly,
        CancellationToken ct)
    {
        if (chosenOnly.BudgetVnd is not { } budget)
        {
            return null;
        }

        var trial = chosenOnly with
        {
            BudgetVnd = chosenOnly.Candidates.Sum(candidate => candidate.EstimatedVisitCost ?? 0m),
        };
        return trial.BudgetVnd > budget && await TryPlanAsync(generation, trial, ct) is { } plan
            ? Offer(PlanOptionKind.IncreaseBudget, trial, plan)
            : null;
    }

    private async Task<IReadOnlyList<BlockedPlace>> FindBlockedAsync(
        ItineraryGenerationService generation,
        IRouteDurationProvider trialRouting,
        RouteDurationMatrix matrix,
        GenerationInput relaxed,
        CancellationToken ct)
    {
        // Shorter visits are an offer of their own, so the reason is for the visit at its full length.
        var diagnosis = new FixedOrderDiagnosis(trialRouting, options.ForTrialRuns(), allowShorterVisits: false);
        var end = matrix.PointCount - 1;
        var blocked = new List<BlockedPlace>();
        var matrixIndex = 0;
        foreach (var place in relaxed.Candidates)
        {
            matrixIndex++;
            var alone = Keep(relaxed, [place.Id]);
            if (await TryPlanAsync(generation, alone, ct) is not null)
            {
                continue;
            }

            if (!matrix.IsReachable(0, matrixIndex)
                || !matrix.IsReachable(matrixIndex, end)
                || !matrix.IsReachable(0, end))
            {
                blocked.Add(new BlockedPlace(place.Id, place.Name, StopInfeasibilityReasons.Unreachable, null));
            }
            else
            {
                var why = await diagnosis.ExplainAsync(alone, [place.Id], ct);
                // The diagnosis names no closing time when the place has no hours that day. Itinerary endpoints keep
                // calling that ClosedAtArrival; the preview tells it apart.
                var reason = why?.Reason == StopInfeasibilityReasons.ClosedAtArrival && why.ClosesAt is null
                    ? StopInfeasibilityReasons.ClosedThatDay
                    : why?.Reason ?? StopInfeasibilityReasons.ExceedsEndTime;
                blocked.Add(new BlockedPlace(
                    place.Id,
                    place.Name,
                    reason,
                    why?.ClosesAt,
                    reason == StopInfeasibilityReasons.ClosedThatDay ? OpenDays(place) : null));
            }
        }

        return blocked;
    }

    private static async Task<GeneratedItineraryPlan?> TryPlanAsync(
        ItineraryGenerationService generation,
        GenerationInput trial,
        CancellationToken ct)
    {
        var result = await generation.GenerateAsync(trial, ct);
        return result.IsSuccess ? result.Value : null;
    }

    private static GenerationInput Keep(GenerationInput input, IReadOnlyList<long> poiIds) => input with
    {
        Candidates = input.Candidates.Where(candidate => poiIds.Contains(candidate.Id)).ToArray(),
        MandatoryPoiIds = poiIds.ToArray(),
    };

    // The values the traveler sends back are copied from the input that was run.
    private static PlanOption Offer(PlanOptionKind kind, GenerationInput trial, GeneratedItineraryPlan plan) =>
        new(
            kind,
            trial.StartAtUtc,
            trial.AvailableMinutes,
            trial.MandatoryPoiIds.ToArray(),
            AllowShorterVisits: false,
            trial.BudgetVnd,
            plan.EndAtUtc,
            ShortenedVisits: [],
            DroppedPoiIds: []);

    private static IReadOnlyList<int> OpenDays(GenerationCandidate place) =>
        place.OpeningHours.Select(hours => (int)hours.DayOfWeek).Distinct().Order().ToArray();

    private static int MinutesUntilLatestReturn(GenerationInput input)
    {
        var local = TimeZoneInfo.ConvertTime(input.StartAtUtc, input.TimeZone);
        return (int)Math.Floor((LatestReturn - local.TimeOfDay).TotalMinutes);
    }

    private static int RoundUpToStep(double minutes) =>
        (int)Math.Ceiling(minutes / ReturnStepMinutes) * ReturnStepMinutes;
}