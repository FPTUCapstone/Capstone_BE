using System.Globalization;
using System.Text;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Common;

public sealed record EvaluatedItinerarySchedule(
    GeneratedItineraryPlan Plan,
    int TotalMatrixTravelMinutes,
    int TotalDurationMinutes,
    DateTimeOffset EndAtUtc,
    decimal TotalEstimatedCost,
    IReadOnlyList<long> VisitPoiIds);

public sealed class ItineraryScheduleEvaluator(SchedulingGenerationOptions? options = null)
{
    private const int AutoRestThresholdMinutes = 150;
    private const int RestDurationMinutes = 30;
    private const int OpeningLookaheadDays = 7;
    private readonly SchedulingGenerationOptions _options = options ?? new SchedulingGenerationOptions();
    private int _evaluationCount;

    /// <summary>How many times <see cref="Evaluate"/> has run on this instance; lets tests check an evaluation budget.</summary>
    internal int EvaluationCount => Volatile.Read(ref _evaluationCount);

    public EvaluatedItinerarySchedule? Evaluate(
        GenerationInput input,
        IReadOnlyList<GenerationCandidate> sequence,
        RouteDurationMatrix matrix,
        IReadOnlyList<GenerationCandidate> matrixCandidates,
        IReadOnlyDictionary<long, int> candidateMatrixIndices,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _evaluationCount);

        if (sequence.Count == 0)
        {
            return null;
        }

        var currentTime = input.StartAtUtc;
        var continuousMinutes = 0;
        var restCount = 0;
        var lunchDone = false;
        var totalCost = 0m;
        var totalMatrixTravelMinutes = 0;
        var items = new List<GeneratedItineraryItem>(sequence.Count * 2);
        var previousIndex = 0;

        for (var sequenceIndex = 0; sequenceIndex < sequence.Count; sequenceIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = sequence[sequenceIndex];
            var candidateIndex = candidateMatrixIndices[candidate.Id];

            totalMatrixTravelMinutes += matrix.GetMinutes(previousIndex, candidateIndex);
            var travelMinutes = MinutesWithBuffer(matrix, previousIndex, candidateIndex, currentTime, input);
            currentTime = currentTime.AddMinutes(travelMinutes);
            continuousMinutes += travelMinutes;

            currentTime = AlignToOpeningHours(currentTime, candidate, input);
            if (currentTime == DateTimeOffset.MinValue)
            {
                return null;
            }

            var departureTime = currentTime.AddMinutes(candidate.VisitDurationMinutes);
            if (!FitsOpeningHours(currentTime, departureTime, candidate, input.TimeZone))
            {
                return null;
            }

            var isMandatoryStop = input.MandatoryPoiIds.Contains(candidate.Id);
            if (!IsWithinBudgetRules(input, candidate, isMandatoryStop))
            {
                return null;
            }

            totalCost += candidate.EstimatedVisitCost ?? 0m;
            if (input.BudgetVnd.HasValue && totalCost > input.BudgetVnd.Value)
            {
                return null;
            }

            items.Add(new GeneratedItineraryItem(
                items.Count + 1,
                candidate.Id,
                candidate.Name,
                ItineraryItemKind.Visit,
                currentTime,
                departureTime,
                isMandatoryStop,
                candidate.EstimatedVisitCost,
                isMandatoryStop ? "Mandatory location" : "Suggested nearby location"));

            continuousMinutes += candidate.VisitDurationMinutes;
            if (IsDiningRest(candidate))
            {
                continuousMinutes = 0;
                restCount++;
            }
            lunchDone |= LunchBreakPolicy.IsLunchMeal(candidate, currentTime, input.TimeZone);
            currentTime = departureTime;
            previousIndex = candidateIndex;

            var nextVisit = sequenceIndex + 1 < sequence.Count ? sequence[sequenceIndex + 1] : null;
            var minutesToNext = nextVisit is null
                ? 0
                : MinutesWithBuffer(matrix, previousIndex, candidateMatrixIndices[nextVisit.Id], currentTime, input);
            var restIsDue = RestIsDueBefore(nextVisit, input, continuousMinutes, restCount, currentTime, minutesToNext);
            if (!lunchDone
                && LunchStartAfterVisit(input, currentTime, nextVisit, minutesToNext, restIsDue) is { } lunchStart)
            {
                // The lunch break is a rest: it resets the continuous time and counts toward the automatic rest.
                var lunchEnd = lunchStart.AddMinutes(LunchBreakPolicy.DurationMinutes);
                items.Add(new GeneratedItineraryItem(
                    items.Count + 1,
                    null,
                    null,
                    ItineraryItemKind.Rest,
                    lunchStart,
                    lunchEnd,
                    false,
                    null,
                    RestStopReasons.LunchCode));

                currentTime = lunchEnd;
                continuousMinutes = 0;
                restCount++;
                lunchDone = true;
            }
            else if (restIsDue)
            {
                var nextIndex = candidateMatrixIndices[nextVisit!.Id];

                var restCandidate = FindQualifiedRestCandidate(
                    matrixCandidates,
                    candidateMatrixIndices,
                    input,
                    previousIndex,
                    nextIndex,
                    currentTime,
                    matrix,
                    items,
                    plannedVisits: sequence);

                if (restCandidate is not null)
                {
                    var restIndex = candidateMatrixIndices[restCandidate.Id];
                    totalMatrixTravelMinutes += matrix.GetMinutes(previousIndex, restIndex);
                    var restArrival = currentTime.AddMinutes(
                        MinutesWithBuffer(matrix, previousIndex, restIndex, currentTime, input));
                    var restDeparture = restArrival.AddMinutes(RestDurationMinutes);

                    items.Add(new GeneratedItineraryItem(
                        items.Count + 1,
                        restCandidate.Id,
                        restCandidate.Name,
                        ItineraryItemKind.Rest,
                        restArrival,
                        restDeparture,
                        false,
                        null,
                        "Suggested rest stop"));

                    currentTime = restDeparture;
                    previousIndex = restIndex;
                }
                else
                {
                    var restEnd = currentTime.AddMinutes(RestDurationMinutes);
                    items.Add(new GeneratedItineraryItem(
                        items.Count + 1,
                        null,
                        null,
                        ItineraryItemKind.Rest,
                        currentTime,
                        restEnd,
                        false,
                        null,
                        "Free/rest time"));

                    currentTime = restEnd;
                }

                continuousMinutes = 0;
                restCount++;
            }
        }

        if (items.All(item => item.Kind != ItineraryItemKind.Visit))
        {
            return null;
        }

        totalMatrixTravelMinutes += matrix.GetMinutes(previousIndex, matrix.PointCount - 1);
        var finalArrivalTime = currentTime.AddMinutes(ReturnMinutesWithBuffer(matrix, previousIndex, currentTime, input));

        if (finalArrivalTime > input.StartAtUtc.AddMinutes(input.AvailableMinutes))
        {
            return null;
        }

        var (itemsWithTravelDurations, initialLeg, returnLeg) = ApplyTravelLegs(
            items,
            matrix,
            candidateMatrixIndices,
            input.TransportMode);
        var totalDurationMinutes = (int)Math.Ceiling((finalArrivalTime - input.StartAtUtc).TotalMinutes);

        var plan = new GeneratedItineraryPlan(
            itemsWithTravelDurations,
            finalArrivalTime,
            totalDurationMinutes,
            totalCost,
            InitialLeg: initialLeg,
            ReturnLeg: returnLeg);

        var visitPoiIds = sequence.Select(c => c.Id).ToArray();

        return new EvaluatedItinerarySchedule(
            plan,
            totalMatrixTravelMinutes,
            totalDurationMinutes,
            finalArrivalTime,
            totalCost,
            visitPoiIds);
    }

    internal static (
        IReadOnlyCollection<GeneratedItineraryItem> Items,
        GeneratedBoundaryLeg InitialLeg,
        GeneratedBoundaryLeg ReturnLeg) ApplyTravelLegs(
        IReadOnlyList<GeneratedItineraryItem> items,
        RouteDurationMatrix matrix,
        IReadOnlyDictionary<long, int> candidateMatrixIndices,
        TransportMode transportMode)
    {
        var locationIndices = new int[items.Count];
        var previousIndex = 0;
        for (var index = 0; index < items.Count; index++)
        {
            if (items[index].PointOfInterestId is { } poiId)
            {
                previousIndex = candidateMatrixIndices[poiId];
            }

            locationIndices[index] = previousIndex;
        }

        var itemsWithTravel = items
            .Select((item, index) => item with
            {
                TravelDurationToNextMinutes = index == items.Count - 1
                    ? null
                    : matrix.GetMinutes(locationIndices[index], locationIndices[index + 1]),
                TravelDistanceToNextMeters = index == items.Count - 1
                    ? null
                    : matrix.GetMeters(locationIndices[index], locationIndices[index + 1]),
                TransportModeToNext = index == items.Count - 1
                    ? null
                    : transportMode,
            })
            .ToArray();

        var initialLeg = new GeneratedBoundaryLeg(
            matrix.GetMinutes(0, locationIndices[0]),
            matrix.GetMeters(0, locationIndices[0]),
            transportMode);
        var returnLeg = new GeneratedBoundaryLeg(
            matrix.GetMinutes(locationIndices[^1], matrix.PointCount - 1),
            matrix.GetMeters(locationIndices[^1], matrix.PointCount - 1),
            transportMode);

        return (itemsWithTravel, initialLeg, returnLeg);
    }

    /// <summary>
    /// When the lunch break must start after a visit that ends at <paramref name="readyAt"/>, or null. The next visit,
    /// if any, is reached after <paramref name="travelMinutes"/>, buffer included. No break is made before a visit that is
    /// itself the traveler's lunch. A free rest that is due (<paramref name="restIsDue"/>) is counted: when it would push
    /// the next visit past the lunch hour, the lunch break takes its place (QA 2026-12-18). The validator asks the same
    /// question of the same plan.
    /// </summary>
    public DateTimeOffset? LunchStartAfterVisit(
        GenerationInput input,
        DateTimeOffset readyAt,
        GenerationCandidate? next,
        int travelMinutes,
        bool restIsDue)
    {
        if (!LunchBreakPolicy.Applies(input))
        {
            return null;
        }

        var restMinutes = restIsDue ? RestDurationMinutes : 0;
        DateTimeOffset? nextDeparture = null;
        if (next is not null)
        {
            var arrival = AlignToOpeningHours(
                readyAt.AddMinutes(restMinutes + travelMinutes), next, input);
            if (arrival != DateTimeOffset.MinValue)
            {
                if (LunchBreakPolicy.IsLunchMeal(next, arrival, input.TimeZone))
                {
                    return null;
                }

                nextDeparture = arrival.AddMinutes(next.VisitDurationMinutes);
            }
        }

        return LunchBreakPolicy.StartAt(input, readyAt, nextDeparture, restMinutes);
    }

    private int TransitionBuffer(RouteDurationMatrix matrix, int fromIndex, int toIndex) =>
        matrix.BufferMinutes(fromIndex, toIndex, _options.TransitionBufferMinutes);

    /// <summary>
    /// Road minutes of a leg that leaves at <paramref name="departureUtc"/>, slowed in a rush hour (UC-10 D3). The plan
    /// keeps the matrix minutes as the leg duration and as the travel objective; this only moves the arrival.
    /// </summary>
    public int RoadMinutes(
        RouteDurationMatrix matrix,
        int fromIndex,
        int toIndex,
        DateTimeOffset departureUtc,
        GenerationInput input) =>
        TrafficOptions.Scale(
            matrix.GetMinutes(fromIndex, toIndex),
            _options.Traffic?.FactorAt(input.TransportMode, departureUtc, input.TimeZone) ?? 1m);

    /// <summary>Minutes from leaving one stop at <paramref name="departureUtc"/> to reaching the next visit, buffer included.</summary>
    public int MinutesWithBuffer(
        RouteDurationMatrix matrix,
        int fromIndex,
        int toIndex,
        DateTimeOffset departureUtc,
        GenerationInput input) =>
        RoadMinutes(matrix, fromIndex, toIndex, departureUtc, input) + TransitionBuffer(matrix, fromIndex, toIndex);

    /// <summary>Minutes from leaving the last stop at <paramref name="departureUtc"/> to the end, return buffer included.</summary>
    public int ReturnMinutesWithBuffer(
        RouteDurationMatrix matrix,
        int fromIndex,
        DateTimeOffset departureUtc,
        GenerationInput input) =>
        RoadMinutes(matrix, fromIndex, matrix.PointCount - 1, departureUtc, input)
        + matrix.BufferMinutes(fromIndex, matrix.PointCount - 1, _options.FinalReturnBufferMinutes);

    /// <summary>
    /// True when a free rest comes now. A rest is only ever between two visits: after the last one the day is over
    /// (QA 2026-12-18, BUG-11).
    /// </summary>
    /// <param name="minutesToNext">Road to <paramref name="next"/>, buffer included.</param>
    public bool RestIsDueBefore(
        GenerationCandidate? next,
        GenerationInput input,
        int continuousMinutes,
        int restCount,
        DateTimeOffset currentTime,
        int minutesToNext) =>
        next is not null
        && NeedsRest(input, continuousMinutes, restCount)
        && !CanDeferRestToDining(next, currentTime, minutesToNext, input);

    public static bool NeedsRest(GenerationInput input, int continuousMinutes, int restCount) =>
        input.RestPreference switch
        {
            RestPreference.Auto => input.AvailableMinutes >= 300
                && restCount == 0
                && continuousMinutes >= AutoRestThresholdMinutes,
            RestPreference.Frequent => continuousMinutes >= 120,
            _ => false,
        };

    /// <summary>
    /// A food or drink stop the traveler chose is a rest, whatever its length, distance or time of day (2026-12-17,
    /// itinerary 1811): sitting down to eat or drink is the break, so no separate free rest is added before it.
    /// </summary>
    public static bool IsDiningRest(GenerationCandidate candidate) =>
        PoiCategoryNames.IsFoodAndDrink(candidate.CategoryName);

    /// <summary>The rest due now is taken at the next stop when it is food or drink and open on arrival.</summary>
    private static bool CanDeferRestToDining(GenerationCandidate next, DateTimeOffset currentTime,
        int minutesToNext, GenerationInput input)
    {
        if (!IsDiningRest(next)) return false;
        var arrival = currentTime.AddMinutes(minutesToNext);
        return AlignToOpeningHours(arrival, next, input) == arrival
            && FitsOpeningHours(arrival, arrival.AddMinutes(next.VisitDurationMinutes), next, input.TimeZone);
    }

    /// <summary>True when <paramref name="poiId"/> is a visit among <paramref name="items"/> (a short list; no allocation).</summary>
    public static bool WasVisited(IReadOnlyList<GeneratedItineraryItem> items, long poiId)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Kind == ItineraryItemKind.Visit && items[i].PointOfInterestId == poiId)
            {
                return true;
            }
        }

        return false;
    }

    /// <param name="itemsSoFar">
    /// Items already scheduled. A sheltered outdoor place can be both a visit and a rest candidate; once visited it is
    /// not suggested again as the rest stop.
    /// </param>
    /// <param name="visitingPoiId">A visit just placed but not yet in <paramref name="itemsSoFar"/>.</param>
    /// <param name="plannedVisits">All visits in this route, including those not yet reached.</param>
    public GenerationCandidate? FindQualifiedRestCandidate(
        IReadOnlyList<GenerationCandidate> candidates,
        IReadOnlyDictionary<long, int> candidateMatrixIndices,
        GenerationInput input,
        int previousIndex,
        int nextIndex,
        DateTimeOffset currentTime,
        RouteDurationMatrix matrix,
        IReadOnlyList<GeneratedItineraryItem> itemsSoFar,
        long? visitingPoiId = null,
        IReadOnlyList<GenerationCandidate>? plannedVisits = null)
    {
        var hasPlannedDining = input.RestPreference != RestPreference.Frequent
            && plannedVisits is not null
            && plannedVisits.Any(v => PoiCategoryNames.IsFoodAndDrink(v.CategoryName));

        return candidates
            .Where(candidate =>
                !input.MandatoryPoiIds.Contains(candidate.Id)
                && IsQualifiedRestCandidate(candidate)
                && (!hasPlannedDining || !PoiCategoryNames.IsFoodAndDrink(candidate.CategoryName))
                && candidate.Id != visitingPoiId
                && !IsPlannedVisit(plannedVisits, candidate.Id)
                && !WasVisited(itemsSoFar, candidate.Id)
                && RestDetourMinutes(matrix, previousIndex, candidateMatrixIndices[candidate.Id], nextIndex)
                    <= MaxRestDetourMinutes)
            .OrderBy(candidate => matrix.GetMinutes(
                previousIndex,
                candidateMatrixIndices[candidate.Id]))
            .ThenBy(candidate => candidate.Id)
            .FirstOrDefault(candidate =>
            {
                var restIndex = candidateMatrixIndices[candidate.Id];
                var restArrival = currentTime.AddMinutes(
                    MinutesWithBuffer(matrix, previousIndex, restIndex, currentTime, input));
                var restDeparture = restArrival.AddMinutes(RestDurationMinutes);
                var nextArrival = restDeparture.AddMinutes(nextIndex == matrix.PointCount - 1
                    ? ReturnMinutesWithBuffer(matrix, restIndex, restDeparture, input)
                    : MinutesWithBuffer(matrix, restIndex, nextIndex, restDeparture, input));
                return FitsOpeningHours(
                        restArrival,
                        restDeparture,
                        candidate,
                        input.TimeZone)
                    && nextArrival <= input.StartAtUtc.AddMinutes(input.AvailableMinutes);
            });
    }

    /// <summary>A place that may host a rest stop: food and drink, cafe, restaurant, rest area or rest stop.</summary>
    public static bool IsQualifiedRestCandidate(GenerationCandidate candidate) =>
        candidate.CategoryName is not null
        && IsRestCategory(candidate.CategoryName);

    /// <summary>
    /// A place used only as a rest stop and never suggested as a visit (REVIEW2 D2: travelers add restaurants
    /// themselves). Rest places are real rest places only (2026-11-11), so this is the same set as
    /// <see cref="IsQualifiedRestCandidate"/>; the solvers use this name where they split visits from rest places.
    /// </summary>
    public static bool IsRestOnlyCandidate(GenerationCandidate candidate) => IsQualifiedRestCandidate(candidate);

    /// <summary>
    /// Real rest places only: food and drink, cafe, restaurant, rest area or stop. Sheltered beaches, natural
    /// attractions, parks and theme or water parks are places to visit: counting them as rest places made a cave the
    /// 30-minute rest stop and hid them from every itinerary as visits (2026-11-11).
    /// </summary>
    public static bool IsRestCategory(string categoryName) =>
        PoiCategoryNames.IsFoodAndDrink(categoryName)
        || Normalize(categoryName) is "food & drink" or "cafe" or "coffee shop" or "restaurant" or "rest area" or "rest stop";

    private static string Normalize(string categoryName) =>
        new string(categoryName
            .Trim()
            .Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character)
                != UnicodeCategory.NonSpacingMark)
            .ToArray())
            .ToLowerInvariant();

    private static bool IsPlannedVisit(IReadOnlyList<GenerationCandidate>? visits, long poiId)
    {
        if (visits is null) return false;
        for (var i = 0; i < visits.Count; i++)
        {
            if (visits[i].Id == poiId) return true;
        }
        return false;
    }

    /// <summary>A rest stop may add at most this many minutes over going straight to the next stop.</summary>
    public const int MaxRestDetourMinutes = 10;

    /// <summary>Extra travel minutes of going previous → rest → next instead of previous → next.</summary>
    public static int RestDetourMinutes(RouteDurationMatrix matrix, int previousIndex, int restIndex, int nextIndex) =>
        matrix.GetMinutes(previousIndex, restIndex)
        + matrix.GetMinutes(restIndex, nextIndex)
        - matrix.GetMinutes(previousIndex, nextIndex);

    /// <summary>
    /// Under a budget a visit needs a known price, except a place the traveler chose: its price is not counted and
    /// clients show it as unknown (UC-10 D4, 2026-12-22).
    /// </summary>
    public static bool IsWithinBudgetRules(GenerationInput input, GenerationCandidate candidate, bool isMandatory) =>
        !input.BudgetVnd.HasValue || candidate.EstimatedVisitCost.HasValue || isMandatory;

    /// <summary>
    /// A window of at most <see cref="SchedulingRequest.MaxNewTripMinutes"/> is a day plan: every stop is on the local
    /// date it starts and never waits for the next morning (UC-10 D1, 2026-12-22). Longer legacy windows may span days.
    /// </summary>
    public static bool IsDayPlan(GenerationInput input) =>
        input.AvailableMinutes <= SchedulingRequest.MaxNewTripMinutes;

    /// <summary>
    /// When the visit can start once the traveler arrives: on the arrival day for a day plan
    /// (<see cref="IsDayPlan"/>), otherwise on the first of the next days it fits.
    /// </summary>
    public static DateTimeOffset AlignToOpeningHours(
        DateTimeOffset arrivalUtc,
        GenerationCandidate candidate,
        GenerationInput input) =>
        AlignToOpeningHours(arrivalUtc, candidate, input.TimeZone, IsDayPlan(input) ? 0 : OpeningLookaheadDays);

    public static DateTimeOffset AlignToOpeningHours(
        DateTimeOffset arrivalUtc,
        GenerationCandidate candidate,
        TimeZoneInfo timeZone) =>
        AlignToOpeningHours(arrivalUtc, candidate, timeZone, OpeningLookaheadDays);

    private static DateTimeOffset AlignToOpeningHours(
        DateTimeOffset arrivalUtc,
        GenerationCandidate candidate,
        TimeZoneInfo timeZone,
        int lookaheadDays)
    {
        // A multi-day window may wait for the next day the visit fits (closed, or not enough time before closing).
        // The caller rejects the schedule if that pushes the trip past its time budget.
        var localArrival = TimeZoneInfo.ConvertTime(arrivalUtc, timeZone);
        for (var day = 0; day <= lookaheadDays; day++)
        {
            var date = localArrival.Date.AddDays(day);
            // A break splits the day and a special day replaces it (UC-52 batch D): the visit fits one interval.
            var intervals = GenerationOpeningSchedule.IntervalsOn(candidate, date);
            for (var index = 0; index < intervals.Count; index++)
            {
                var opening = intervals[index];
                DateTimeOffset openUtc = TimeZoneInfo.ConvertTimeToUtc(date.Add(opening.Open.ToTimeSpan()), timeZone);
                DateTimeOffset closeUtc = TimeZoneInfo.ConvertTimeToUtc(date.Add(opening.Close.ToTimeSpan()), timeZone);
                var start = arrivalUtc > openUtc ? arrivalUtc : openUtc;
                if (start.AddMinutes(candidate.VisitDurationMinutes) <= closeUtc)
                {
                    return start;
                }
            }
        }

        return DateTimeOffset.MinValue;
    }

    public static bool FitsOpeningHours(
        DateTimeOffset arrivalUtc,
        DateTimeOffset departureUtc,
        GenerationCandidate candidate,
        TimeZoneInfo timeZone)
    {
        var localArrival = TimeZoneInfo.ConvertTime(arrivalUtc, timeZone);
        var localDeparture = TimeZoneInfo.ConvertTime(departureUtc, timeZone);
        if (localArrival.Date != localDeparture.Date)
        {
            return false;
        }

        var intervals = GenerationOpeningSchedule.IntervalsOn(candidate, localArrival.Date);
        for (var index = 0; index < intervals.Count; index++)
        {
            var opening = intervals[index];
            if (localArrival.TimeOfDay >= opening.Open.ToTimeSpan()
                && localDeparture.TimeOfDay <= opening.Close.ToTimeSpan())
            {
                return true;
            }
        }

        return false;
    }
}