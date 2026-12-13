using System.Diagnostics;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Geo;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.AdjustItems;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Explanation;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Planning;
using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Application.Features.Trips.Common;
using TripMate.Application.Features.Trips.Create;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Trips.Planning;

/// <summary>One planned day: its frame, the chosen places given to it, its share of the budget and its plan.</summary>
internal sealed record TripDayPlan(
    TripDayFrame Frame,
    IReadOnlyList<long> ChosenIds,
    decimal? BudgetVnd,
    GeneratedItineraryPlan Plan);

internal sealed record TripPlan(
    IReadOnlyList<TripDayPlan> Days,
    IReadOnlyCollection<string> PreferenceTokens,
    IReadOnlyDictionary<long, ExplanationPoiMetadata> PoiMetadata,
    long RankingMilliseconds);

/// <summary>
/// The computing phase of a trip (spec 5.2): candidates are loaded and ranked once, chosen places and suggestions
/// are split over the days, then every day is planned like a single-day itinerary. Saves nothing.
/// </summary>
public sealed class TripPlanner(
    IApplicationDbContext dbContext,
    IRouteDurationProvider routeDurationProvider,
    PoiRankingOrchestrator poiRankingOrchestrator,
    SchedulingGenerationOptions? generationOptions = null,
    TimeOfDayOptions? timeOfDayOptions = null,
    WeightedRequestInputsFactory? weightedInputsFactory = null)
{
    /// <summary>The routing service takes 25 points; a day needs its start and its end besides its places.</summary>
    private const int MaxPlacesPerDayMatrix = 23;

    /// <summary>
    /// The one matrix the rebalancing uses. Kept at 24 points so that it and four day matrices stay within the
    /// 3,000 elements of spec 5.2.
    /// </summary>
    private const int MaxRebalancePoints = 24;

    private const string DayKey = "dayNo";

    internal async Task<Result<TripPlan>> PlanAsync(
        CreateTripCommand command,
        Func<CancellationToken, Task<bool>> renewLease,
        CancellationToken cancellationToken)
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(command.TimeZoneId.Trim());
        var chosenIds = (command.MandatoryPoiIds ?? []).Distinct().ToArray();
        var profile = await dbContext.TravelerProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == command.TravelerUserId, cancellationToken);
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens(profile?.InterestTagsJson);
        var pois = await dbContext.PointsOfInterest
            .WithPlanningDetails(
                command.ExplorationLatitude,
                command.ExplorationLongitude,
                command.SearchRadiusKm,
                command.LodgingPoiId is { } lodgingId ? [.. chosenIds, lodgingId] : chosenIds,
                command.EndPoiId)
            .ToListAsync(cancellationToken);
        var poisById = pois.ToDictionary(poi => poi.Id);
        var metadata = pois.ToDictionary(
            poi => poi.Id,
            poi => new ExplanationPoiMetadata(
                poi.Name,
                poi.Category?.Name,
                poi.PoiTags.Select(mapping => mapping.Tag.Name).ToArray()));
        var accommodationIds = await PlanningPoiEligibility.AccommodationPoiIdsAsync(dbContext, cancellationToken);

        PointOfInterest? lodging = null;
        if (command.LodgingPoiId is { } requestedLodging)
        {
            lodging = poisById.GetValueOrDefault(requestedLodging);
            if (lodging is null
                || lodging.Status != PointOfInterestStatus.Active
                || !accommodationIds.Contains(requestedLodging)
                || chosenIds.Contains(requestedLodging))
            {
                return Result.Failure<TripPlan>(
                    TripErrorCodes.LodgingUnavailable,
                    "The selected lodging is unavailable.");
            }
        }

        var endPoi = command.EndPoiId is { } endId ? poisById.GetValueOrDefault(endId) : null;
        if (command.EndPoiId.HasValue && endPoi is null)
        {
            return Infeasible(CreateSchedulingRequestCommandHandler.UnavailableEndPoiMessage);
        }

        var blocked = chosenIds
            .Select(id => PlanningPoiEligibility.ChosenPlaceBlockReason(
                poisById.GetValueOrDefault(id),
                accommodationIds,
                id))
            .OfType<string>()
            .ToArray();
        if (blocked.Contains(StopInfeasibilityReasons.Accommodation))
        {
            return Infeasible("Cơ sở lưu trú chỉ có thể dùng làm điểm xuất phát.");
        }

        if (blocked.Length > 0)
        {
            return Infeasible(CreateSchedulingRequestCommandHandler.UnavailableMandatoryPoiMessage);
        }

        if (command.TransportMode == TransportMode.PublicTransit
            && !routeDurationProvider.SupportsTransportMode(command.TransportMode))
        {
            return Infeasible(CreateSchedulingRequestCommandHandler.UnsupportedPublicTransitMessage);
        }

        if (command.BudgetVnd is { } budget
            && (chosenIds.Any(id => poisById[id].EstimatedVisitCost is null)
                || chosenIds.Sum(id => poisById[id].EstimatedVisitCost ?? 0m) > budget))
        {
            return Infeasible("The chosen places do not fit the trip budget.");
        }

        // The search radius only bounds what the system suggests; a place the traveler chose is never too far.
        var suggestible = pois
            .Where(PlanningPoiEligibility.IsPlanningReady)
            .Where(poi => !chosenIds.Contains(poi.Id)
                && poi.Id != command.EndPoiId
                && PlanningPoiEligibility.IsAutoSchedulable(poi, accommodationIds)
                && GeoDistance.EquirectangularKilometers(
                    command.ExplorationLatitude,
                    command.ExplorationLongitude,
                    poi.Latitude,
                    poi.Longitude) <= command.SearchRadiusKm)
            .ToArray();
        if (suggestible.Length == 0 && chosenIds.Length == 0)
        {
            return Infeasible("No selectable locations were found in the selected area.");
        }

        var rankingStartedAt = Stopwatch.GetTimestamp();
        var ranking = await poiRankingOrchestrator.BuildRankingAsync(
            new PoiRankingInput(
                command.TravelerUserId,
                tokens,
                suggestible
                    .Select(poi => PoiRankingInputCandidate.From(
                        poi,
                        command.ExplorationLatitude,
                        command.ExplorationLongitude))
                    .ToArray()),
            cancellationToken);
        var rankingMilliseconds = (long)Stopwatch.GetElapsedTime(rankingStartedAt).TotalMilliseconds;
        var pooled = suggestible
            .Where(poi => ranking.ProviderPoolPoiIds.Contains(poi.Id))
            .Select(poi => ranking.Entries[poi.Id])
            .ToArray();
        var suggestions = MatrixCandidateSelector.Select([], pooled, pooled.Length).OrderedPoiIds
            .Select(id => CreateSchedulingRequestCommandHandler.ToCandidate(poisById[id], tokens, ranking.Entries[id]))
            .ToArray();
        var chosen = chosenIds
            .Select(id => CreateSchedulingRequestCommandHandler.ToCandidate(poisById[id], tokens, rankingEntry: null))
            .ToArray();

        var effective = await EffectiveSchedulingSettings.ResolveAsync(
            dbContext,
            generationOptions ?? new SchedulingGenerationOptions(),
            routeDurationProvider,
            command.TransportMode,
            cancellationToken);
        var frames = TripDayLayout.Build(command, timeZone, lodging, endPoi);
        var inputsFactory = weightedInputsFactory ?? new WeightedRequestInputsFactory(new PersonalParamsFactory());
        var lovedCategories = inputsFactory.DeriveLovedCategories(profile);

        // The ranking above and the rebalancing below can each take most of a lease on their own.
        if (!await renewLease(cancellationToken))
        {
            return LeaseLost();
        }

        var chosenByDay = ChosenPlaceSplitter.Split(frames, chosen);
        chosenByDay = await RebalanceAsync(
            command,
            timeZone,
            frames,
            chosen,
            chosenByDay,
            effective,
            lovedCategories,
            minimumPerDay: suggestions.Length == 0 ? 1 : 0,
            cancellationToken);
        var suggestionsByDay = SuggestionSplitter.Split(
            frames,
            chosenByDay,
            chosen,
            suggestions,
            Math.Min(MaxPlacesPerDayMatrix, effective.Options.EffectiveMaxMatrixCandidates));

        var candidatesById = chosen.Concat(suggestions).ToDictionary(candidate => candidate.Id);
        var chosenCost = frames
            .Select(frame => chosenByDay[frame.DayNo].Sum(id => poisById[id].EstimatedVisitCost ?? 0m))
            .ToArray();
        var spent = 0m;
        var days = new List<TripDayPlan>(frames.Count);
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            if (!await renewLease(cancellationToken))
            {
                return LeaseLost();
            }

            var candidates = chosenByDay[frame.DayNo]
                .Concat(suggestionsByDay[frame.DayNo])
                .Select(id => candidatesById[id])
                .ToArray();
            if (candidates.Length == 0)
            {
                return DayFailure(frame.DayNo, "No places are available for this day.");
            }

            var dayBudget = TripDayBudget.For(command.BudgetVnd, spent, chosenCost[index..]);
            var routing = await FetchMatrixAsync(
                effective.RouteDurationProvider,
                candidates.Select(candidate => candidate.Location).Prepend(frame.Start).Append(frame.End),
                command.TransportMode,
                cancellationToken);
            var input = BuildDayInput(
                command, timeZone, frame, candidates, chosenByDay[frame.DayNo], dayBudget, lovedCategories);
            var weighted = effective.Options.Csp.Mode == ObjectiveMode.WeightedUtility
                ? inputsFactory.Create(input.Candidates, profile, input, ranking.OutcomeCategory)
                : null;
            var day = await DayPlanner.PlanAsync(
                input,
                command.AllowShorterVisits,
                weighted,
                routing,
                effective.Options,
                timeOfDayOptions ?? new TimeOfDayOptions(),
                candidates.Select(candidate => poisById[candidate.Id]).ToArray(),
                (shortened, overtime, token) =>
                    FillOvertimeDraftAsync(shortened, overtime, routing, effective.Options, token),
                cancellationToken);
            if (day.Plan.IsFailure)
            {
                return DayFailure(
                    frame.DayNo,
                    day.Plan.ErrorMessage ?? "The selected constraints cannot produce an itinerary.",
                    day.Plan.ErrorCode);
            }

            if (day.Plan.Value.Items.All(item => item.Kind != ItineraryItemKind.Visit))
            {
                return DayFailure(frame.DayNo, "No place can be visited on this day.");
            }

            spent += day.Plan.Value.TotalEstimatedCost;
            days.Add(new TripDayPlan(frame, chosenByDay[frame.DayNo], dayBudget, day.Plan.Value));
        }

        return Result.Success(new TripPlan(days, tokens, metadata, rankingMilliseconds));
    }

    private async Task<IReadOnlyDictionary<int, IReadOnlyList<long>>> RebalanceAsync(
        CreateTripCommand command,
        TimeZoneInfo timeZone,
        IReadOnlyList<TripDayFrame> frames,
        IReadOnlyList<GenerationCandidate> chosen,
        IReadOnlyDictionary<int, IReadOnlyList<long>> split,
        EffectiveSchedulingSettings effective,
        IReadOnlySet<string>? lovedCategories,
        int minimumPerDay,
        CancellationToken cancellationToken)
    {
        var points = chosen.Select(candidate => candidate.Location)
            .Concat(frames.SelectMany(frame => new[] { frame.Start, frame.End }))
            .Distinct()
            .ToArray();
        // Above the limit the split stays as it is; a day that is too full becomes an over-time draft.
        if (chosen.Count == 0 || points.Length > MaxRebalancePoints)
        {
            return split;
        }

        var routing = await FetchMatrixAsync(
            effective.RouteDurationProvider, points, command.TransportMode, cancellationToken);
        var byId = chosen.ToDictionary(candidate => candidate.Id);
        return await ChosenPlaceSplitter.RebalanceAsync(
            split,
            frames,
            chosen,
            async (dayNo, ids, token) =>
            {
                var input = BuildDayInput(
                    command,
                    timeZone,
                    frames[dayNo - 1],
                    ids.Select(id => byId[id]).ToArray(),
                    ids,
                    budgetVnd: null,
                    lovedCategories);
                if (command.AllowShorterVisits)
                {
                    input = await ShorterVisitFitter.ShortenChosenAsync(input, routing, effective.Options, token);
                }

                var plan = await ItineraryGenerationService.ForTrialRuns(routing, effective.Options)
                    .GenerateAsync(input, token);
                return plan.IsSuccess ? plan.Value.EndAtUtc : null;
            },
            cancellationToken,
            minimumPerDay);
    }

    private static async Task<SubsetRouteDurationProvider> FetchMatrixAsync(
        IRouteDurationProvider routing,
        IEnumerable<RoutePoint> points,
        TransportMode transportMode,
        CancellationToken cancellationToken)
    {
        var distinct = points.Distinct().ToArray();
        return new SubsetRouteDurationProvider(
            distinct,
            await routing.GetMatrixAsync(distinct, transportMode, cancellationToken));
    }

    private static GenerationInput BuildDayInput(
        CreateTripCommand command,
        TimeZoneInfo timeZone,
        TripDayFrame frame,
        IReadOnlyCollection<GenerationCandidate> candidates,
        IReadOnlyList<long> mandatoryIds,
        decimal? budgetVnd,
        IReadOnlySet<string>? lovedCategories) =>
        new(
            frame.StartAtUtc,
            timeZone,
            frame.Start,
            frame.End,
            frame.AvailableMinutes,
            command.TransportMode,
            command.RestPreference,
            budgetVnd,
            candidates,
            mandatoryIds,
            lovedCategories,
            command.LunchBreak);

    /// <summary>
    /// As for a single-day draft that left places out: its spare time is filled, here only from the day's own pool,
    /// so a place never turns up on two days.
    /// </summary>
    private static async Task<GeneratedItineraryPlan> FillOvertimeDraftAsync(
        GenerationInput input,
        OvertimeDraft.Outcome overtime,
        IRouteDurationProvider routing,
        SchedulingGenerationOptions options,
        CancellationToken cancellationToken)
    {
        var windowEnd = input.StartAtUtc.AddMinutes(input.AvailableMinutes);
        if ((windowEnd - overtime.Plan.EndAtUtc).TotalMinutes < SpareTimeFill.MinSpareMinutes)
        {
            return overtime.Plan;
        }

        var stops = overtime.Plan.Items
            .Where(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId.HasValue)
            .OrderBy(item => item.SequenceNo)
            .Select(item => new ItineraryStop(item.PointOfInterestId!.Value))
            .ToArray();
        var places = input.Candidates
            .Where(candidate => !input.MandatoryPoiIds.Contains(candidate.Id)
                && stops.All(stop => stop.PoiId != candidate.Id))
            .Take(SpareTimeFill.MaxFillCandidates)
            .ToArray();
        if (places.Length == 0)
        {
            return overtime.Plan;
        }

        var fillInput = input with { MandatoryPoiIds = stops.Select(stop => stop.PoiId).ToArray() };
        var generation = new ItineraryGenerationService(routing, options);
        var filled = await SpareTimeFill.FillAsync(
            windowEnd,
            input.Start,
            input.End,
            stops,
            overtime.Plan,
            places.Select(place => place.Id).ToArray(),
            input.Candidates.ToDictionary(candidate => candidate.Id, candidate => candidate.Location),
            AdjustItineraryItemsCommand.MaxStops,
            async (trial, ct) =>
            {
                var result = await generation.GenerateFixedOrderAsync(
                    fillInput,
                    trial.Select(stop => stop.PoiId).ToArray(),
                    ct);
                return result.IsSuccess ? result.Value : null;
            },
            cancellationToken);
        if (filled is null)
        {
            return overtime.Plan;
        }

        return filled.Plan with
        {
            Items = filled.Plan.Items
                .Select(item => item.PointOfInterestId is { } poiId && filled.AddedPoiIds.Contains(poiId)
                    ? item with { AddedByFill = true, IsMandatory = false }
                    : item)
                .ToArray(),
        };
    }

    private static Result<TripPlan> LeaseLost() =>
        Result.Failure<TripPlan>(
            SchedulingErrorCodes.GenerationTemporarilyUnavailable,
            "The trip is being generated by another request. Please try again.");

    private static Result<TripPlan> Infeasible(string message) =>
        Result.Failure<TripPlan>(SchedulingErrorCodes.ConstraintsInfeasible, message);

    private static Result<TripPlan> DayFailure(int dayNo, string message, string? errorCode = null) =>
        Result.Failure<TripPlan>(
            errorCode == SchedulingErrorCodes.GenerationTimedOut
                ? SchedulingErrorCodes.GenerationTimedOut
                : SchedulingErrorCodes.ConstraintsInfeasible,
            $"Day {dayNo}: {message}",
            new Dictionary<string, object?> { [DayKey] = dayNo });
}