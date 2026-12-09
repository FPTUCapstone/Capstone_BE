using System.Globalization;
using System.Text;

using TripMate.Application.Features.Itineraries.Common;
using TripMate.Domain.Constants;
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
    public const int MaxDiningRestApproachMinutes = 15;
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

            var matrixLegTravel = matrix.GetMinutes(previousIndex, candidateIndex);
            totalMatrixTravelMinutes += matrixLegTravel;
            var travelMinutes = matrixLegTravel + _options.TransitionBufferMinutes;
            currentTime = currentTime.AddMinutes(travelMinutes);
            continuousMinutes += travelMinutes;

            currentTime = AlignToOpeningHours(currentTime, candidate, input.TimeZone);
            if (currentTime == DateTimeOffset.MinValue)
            {
                return null;
            }

            var departureTime = currentTime.AddMinutes(candidate.VisitDurationMinutes);
            if (!FitsOpeningHours(currentTime, departureTime, candidate, input.TimeZone))
            {
                return null;
            }

            if (input.BudgetVnd.HasValue && candidate.EstimatedVisitCost is null)
            {
                return null;
            }

            totalCost += candidate.EstimatedVisitCost ?? 0m;
            if (input.BudgetVnd.HasValue && totalCost > input.BudgetVnd.Value)
            {
                return null;
            }

            var isMandatoryStop = input.MandatoryPoiIds.Contains(candidate.Id);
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
            if (IsDiningRest(candidate, currentTime, input.TimeZone))
            {
                continuousMinutes = 0;
                restCount++;
            }
            lunchDone |= LunchBreakPolicy.IsLunchMeal(candidate, currentTime, input.TimeZone);
            currentTime = departureTime;
            previousIndex = candidateIndex;

            var nextVisit = sequenceIndex + 1 < sequence.Count ? sequence[sequenceIndex + 1] : null;
            if (!lunchDone
                && LunchStartAfterVisit(
                    input,
                    currentTime,
                    nextVisit,
                    nextVisit is null ? 0 : matrix.GetMinutes(previousIndex, candidateMatrixIndices[nextVisit.Id])) is { } lunchStart)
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
            else if (NeedsRest(input, continuousMinutes, restCount)
                && !CanDeferRestToDining(nextVisit, currentTime,
                    nextVisit is null ? 0 : matrix.GetMinutes(previousIndex, candidateMatrixIndices[nextVisit.Id]), input))
            {
                var nextIndex = sequenceIndex + 1 < sequence.Count
                    ? candidateMatrixIndices[sequence[sequenceIndex + 1].Id]
                    : matrix.PointCount - 1;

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
                    var restLegTravel = matrix.GetMinutes(previousIndex, restIndex);
                    totalMatrixTravelMinutes += restLegTravel;
                    var restArrival = currentTime.AddMinutes(restLegTravel + _options.TransitionBufferMinutes);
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

        var finalLegTravel = matrix.GetMinutes(previousIndex, matrix.PointCount - 1);
        totalMatrixTravelMinutes += finalLegTravel;
        var finalArrivalTime = currentTime.AddMinutes(finalLegTravel + _options.FinalReturnBufferMinutes);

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
    /// if any, is reached after <paramref name="travelMinutes"/> of road plus the transition buffer. No break is made
    /// before a visit that is itself the traveler's lunch. The validator asks the same question of the same plan.
    /// </summary>
    public DateTimeOffset? LunchStartAfterVisit(
        GenerationInput input,
        DateTimeOffset readyAt,
        GenerationCandidate? next,
        int travelMinutes)
    {
        if (!LunchBreakPolicy.Applies(input))
        {
            return null;
        }

        DateTimeOffset? nextDeparture = null;
        if (next is not null)
        {
            var arrival = AlignToOpeningHours(
                readyAt.AddMinutes(travelMinutes + _options.TransitionBufferMinutes), next, input.TimeZone);
            if (arrival != DateTimeOffset.MinValue)
            {
                if (LunchBreakPolicy.IsLunchMeal(next, arrival, input.TimeZone))
                {
                    return null;
                }

                nextDeparture = arrival.AddMinutes(next.VisitDurationMinutes);
            }
        }

        return LunchBreakPolicy.StartAt(input, readyAt, nextDeparture);
    }

    public static bool NeedsRest(GenerationInput input, int continuousMinutes, int restCount) =>
        input.RestPreference switch
        {
            RestPreference.Auto => input.AvailableMinutes >= 300
                && restCount == 0
                && continuousMinutes >= AutoRestThresholdMinutes,
            RestPreference.Frequent => continuousMinutes >= 120,
            _ => false,
        };

    /// <summary>An explicit dining stop can satisfy rest without losing its visit cost or editing identity.</summary>
    public static bool IsDiningRest(GenerationCandidate candidate, DateTimeOffset arrival, TimeZoneInfo timeZone)
    {
        if (candidate.VisitDurationMinutes < RestDurationMinutes
            || !PoiCategoryNames.IsFoodAndDrink(candidate.CategoryName)) return false;
        if (candidate.HasShelter || candidate.IndoorOutdoor == IndoorOutdoorType.Indoor) return true;

        var localArrival = TimeZoneInfo.ConvertTime(arrival, timeZone).DateTime;
        var localDeparture = localArrival.AddMinutes(candidate.VisitDurationMinutes);
        for (var day = localArrival.Date; day <= localDeparture.Date; day = day.AddDays(1))
        {
            if (localArrival < day.AddHours(14).AddMinutes(30) && localDeparture > day.AddHours(11)) return false;
        }
        return true;
    }

    public bool CanDeferRestToDining(GenerationCandidate? next, DateTimeOffset currentTime,
        int travelMinutes, GenerationInput input)
    {
        if (next is null || !PoiCategoryNames.IsFoodAndDrink(next.CategoryName)) return false;
        var arrival = AlignToOpeningHours(currentTime.AddMinutes(travelMinutes + _options.TransitionBufferMinutes), next, input.TimeZone);
        return arrival != DateTimeOffset.MinValue
            && arrival <= currentTime.AddMinutes(MaxDiningRestApproachMinutes)
            && IsDiningRest(next, arrival, input.TimeZone)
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
                    matrix.GetMinutes(previousIndex, restIndex)
                    + _options.TransitionBufferMinutes);
                var restDeparture = restArrival.AddMinutes(RestDurationMinutes);
                var nextArrival = restDeparture.AddMinutes(
                    matrix.GetMinutes(restIndex, nextIndex)
                    + (nextIndex == matrix.PointCount - 1
                        ? _options.FinalReturnBufferMinutes
                        : _options.TransitionBufferMinutes));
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

    public static DateTimeOffset AlignToOpeningHours(
        DateTimeOffset arrivalUtc,
        GenerationCandidate candidate,
        TimeZoneInfo timeZone)
    {
        // A trip is one continuous window that may span several days: when the visit no longer fits
        // today (closed, or not enough time before closing), wait for the next day it does fit.
        // The caller rejects the schedule if that pushes the trip past its time budget.
        var localArrival = TimeZoneInfo.ConvertTime(arrivalUtc, timeZone);
        for (var day = 0; day <= OpeningLookaheadDays; day++)
        {
            var date = localArrival.Date.AddDays(day);
            var opening = candidate.OpeningHours.SingleOrDefault(hours =>
                hours.DayOfWeek == (byte)date.DayOfWeek);
            if (opening is null)
            {
                continue;
            }

            DateTimeOffset openUtc = TimeZoneInfo.ConvertTimeToUtc(date.Add(opening.OpenTime.ToTimeSpan()), timeZone);
            DateTimeOffset closeUtc = TimeZoneInfo.ConvertTimeToUtc(date.Add(opening.CloseTime.ToTimeSpan()), timeZone);
            var start = arrivalUtc > openUtc ? arrivalUtc : openUtc;
            if (start.AddMinutes(candidate.VisitDurationMinutes) <= closeUtc)
            {
                return start;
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
        var opening = candidate.OpeningHours.SingleOrDefault(hours =>
            hours.DayOfWeek == (byte)localArrival.DayOfWeek);

        return opening is not null
            && localArrival.Date == localDeparture.Date
            && localArrival.TimeOfDay >= opening.OpenTime.ToTimeSpan()
            && localDeparture.TimeOfDay <= opening.CloseTime.ToTimeSpan();
    }
}