using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Geo;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Planning;
using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Application.Features.Scheduling.Weather;
using TripMate.Application.Features.Trips.Common;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.Common;

public sealed class ItineraryVersionService(
    IApplicationDbContext dbContext,
    IRouteDurationProvider routeDurationProvider,
    SchedulingGenerationOptions? generationOptions = null,
    TimeOfDayOptions? timeOfDayOptions = null,
    WeightedRequestInputsFactory? weightedInputsFactory = null,
    PoiRankingOrchestrator? poiRankingOrchestrator = null,
    SchedulingWeatherForecaster? schedulingWeather = null)
    : IItineraryVersionService
{
    public async Task<Result<Itinerary>> CreateRegeneratedVersionAsync(
        Itinerary source,
        SchedulingRequest request,
        CancellationToken cancellationToken)
    {
        if (request.TransportMode == TransportMode.PublicTransit
            && !routeDurationProvider.SupportsTransportMode(request.TransportMode))
        {
            return UnsupportedPublicTransit();
        }

        // UC-10 fill prompt: a regenerated draft may have spare time again, so the prompt may ask once more. Nothing
        // is saved when regeneration fails.
        request.ReopenFillPrompt();

        var effective = await ResolveSettingsAsync(request, cancellationToken);
        var effectiveGenerationOptions = effective.Options;
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId);
        var travelerProfile = await dbContext.TravelerProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.UserId == request.TravelerUserId, cancellationToken);
        var preferenceTokens = TravelerPreferenceScoring.ParsePreferenceTokens(travelerProfile?.InterestTagsJson);
        var mandatoryIds = JsonSerializer.Deserialize<long[]>(request.MandatoryPoiIdsJson) ?? [];
        var pois = await LoadRelevantActivePoisAsync(request, mandatoryIds, cancellationToken);
        var currentStops = await dbContext.Itineraries
            .AsNoTracking()
            .Where(itinerary => itinerary.Id == source.Id)
            .SelectMany(itinerary => itinerary.Items)
            .OrderBy(item => item.SequenceNo)
            .Select(item => new { item.Kind, item.PointOfInterestId })
            .ToListAsync(cancellationToken);
        // Optional places already suggested in this series, with the latest version that had them.
        var lastSuggestedVersions = await dbContext.Itineraries
            .AsNoTracking()
            .Where(itinerary => itinerary.SchedulingRequestId == request.Id
                && itinerary.Version <= source.Version)
            .SelectMany(
                itinerary => itinerary.Items.Where(item => item.Kind == ItineraryItemKind.Visit
                    && item.PointOfInterestId != null),
                (itinerary, item) => new { PoiId = item.PointOfInterestId!.Value, itinerary.Version })
            .GroupBy(entry => entry.PoiId)
            .Select(group => new { PoiId = group.Key, Version = group.Max(entry => entry.Version) })
            .ToDictionaryAsync(entry => entry.PoiId, entry => entry.Version, cancellationToken);
        foreach (var mandatoryId in mandatoryIds)
        {
            lastSuggestedVersions.Remove(mandatoryId);
        }

        // UC-10 draft overflow (5.3): a stay the traveler typed is kept when regenerating.
        var customStays = await LoadCustomStaysAsync(source.Id, cancellationToken);

        var endPoi = request.EndPointOfInterestId.HasValue
            ? pois.SingleOrDefault(poi => poi.Id == request.EndPointOfInterestId.Value)
            : null;
        if (request.EndPointOfInterestId.HasValue && endPoi is null)
        {
            return Result.Failure<Itinerary>(
                ItineraryErrorCodes.ConstraintsInfeasible,
                "The saved ending location is no longer available.");
        }

        // pois is already materialized in memory here, so the accommodation lookup is pre-fetched
        // once into a set rather than letting IsAutoSchedulable issue one query per POI.
        var accommodationPoiIds = await PlanningPoiEligibility.AccommodationPoiIdsAsync(dbContext, cancellationToken);
        var reservedIds = await TripDayPlaces.ReservedAsync(dbContext, request, cancellationToken);
        var eligiblePois = pois
            .Where(PlanningPoiEligibility.IsPlanningReady)
            // UC-10 multi-day: a day never takes a place another day of the trip holds.
            .Where(poi => mandatoryIds.Contains(poi.Id) || !reservedIds.Contains(poi.Id))
            .Where(poi => PlanningPoiEligibility.IsAutoSchedulable(poi, accommodationPoiIds) || mandatoryIds.Contains(poi.Id))
            // The search radius only bounds what the system suggests, as in create.
            .Where(poi => mandatoryIds.Contains(poi.Id) || GeoDistance.EquirectangularKilometers(
                request.ExplorationLatitude,
                request.ExplorationLongitude,
                poi.Latitude,
                poi.Longitude) <= request.SearchRadiusKm)
            .ToArray();

        // UC-10 item 6 (D4): rank optional places exactly like create does (rules, behavior and the AI provider),
        // so what the traveler just removed or added already shapes the next suggestion. Mandatory places are
        // never ranked. The "other places first" tiers below still decide before any score does.
        PoiRankingSnapshot? ranking = poiRankingOrchestrator is null
            ? null
            : await poiRankingOrchestrator.BuildRankingAsync(
                new PoiRankingInput(
                    request.TravelerUserId,
                    preferenceTokens,
                    eligiblePois
                        .Where(poi => !mandatoryIds.Contains(poi.Id))
                        .Select(poi => PoiRankingInputCandidate.From(
                            poi,
                            request.ExplorationLatitude,
                            request.ExplorationLongitude))
                        .ToArray()),
                cancellationToken);

        var scoredCandidates = ranking is null
            ? eligiblePois.Select(poi => ToRuleScoredCandidate(poi, preferenceTokens))
            // As in create: an optional place outside the ranked pool is dropped, a mandatory one has no score.
            : eligiblePois
                .Where(poi => mandatoryIds.Contains(poi.Id) || ranking.Entries.ContainsKey(poi.Id))
                .Select(poi => CreateSchedulingRequestCommandHandler.ToCandidate(
                    poi,
                    preferenceTokens,
                    ranking.Entries.GetValueOrDefault(poi.Id)));
        var candidates = LimitMatrixCandidates(
            PreferOtherPlaces(scoredCandidates.ToArray(), lastSuggestedVersions),
            mandatoryIds);
        if (effectiveGenerationOptions.Csp.Mode == ObjectiveMode.WeightedUtility)
        {
            candidates = NormalizeEffectiveDesirabilityScores(candidates);
        }

        // The pace scales optional places first; a stay the traveler typed then wins over the policy.
        var inputsFactory = weightedInputsFactory ?? new WeightedRequestInputsFactory(new PersonalParamsFactory());
        candidates = inputsFactory.ApplyVisitDurations(candidates, mandatoryIds, travelerProfile);
        candidates = WithStays(candidates, customStays);

        var end = (await TripDayEnd.ResolveAsync(dbContext, request, cancellationToken)).Point;
        var lovedCategories = inputsFactory.DeriveLovedCategories(travelerProfile);
        var input = new GenerationInput(
            request.StartAtUtc,
            timeZone,
            new RoutePoint(request.StartLatitude, request.StartLongitude),
            end,
            request.AvailableMinutes,
            request.TransportMode,
            request.RestPreference,
            request.BudgetVnd,
            candidates,
            mandatoryIds,
            lovedCategories,
            request.LunchBreak);
        var routing = new MemoizingRouteDurationProvider(effective.RouteDurationProvider);
        WeightedRequestInputs? weightedInputs = null;
        if (effectiveGenerationOptions.Csp.Mode == ObjectiveMode.WeightedUtility)
        {
            // A regenerated itinerary reads the forecast again (UC-10 A3, W5).
            weightedInputs = inputsFactory.Create(
                input.Candidates,
                travelerProfile,
                input,
                ranking?.OutcomeCategory ?? PoiRankingOutcomeCategory.ProviderSkipped,
                weather: await SchedulingWeatherForecaster.LoadOrNoneAsync(schedulingWeather, input, cancellationToken));
        }

        // The same planner as creation, so an over-time draft can be regenerated too (QA 2026-12-18).
        var day = await DayPlanner.PlanAsync(
            input,
            request.AllowShorterVisits,
            weightedInputs,
            routing,
            effectiveGenerationOptions,
            timeOfDayOptions ?? new TimeOfDayOptions(),
            pois,
            cancellationToken);
        var plan = day.Plan;
        if (plan.IsFailure)
        {
            return Result.Failure<Itinerary>(
                plan.ErrorCode == SchedulingErrorCodes.GenerationTimedOut
                    ? ItineraryErrorCodes.GenerationTimedOut
                    : ItineraryErrorCodes.ConstraintsInfeasible,
                plan.ErrorMessage ?? "The saved constraints cannot produce an itinerary.");
        }

        // Nothing else fits: keep the current version instead of saving an identical copy.
        // The same places in another visit order are not an alternative for the traveler.
        if (plan.Value.Items
            .Select(item => (item.Kind, item.PointOfInterestId))
            .ToHashSet()
            .SetEquals(currentStops.Select(stop => (stop.Kind, stop.PointOfInterestId))))
        {
            return Result.Failure<Itinerary>(
                ItineraryErrorCodes.NoAlternative,
                SchedulingMessages.NoAlternativePlaces);
        }

        var title = source.Title ?? $"Generated itinerary - {request.StartAtUtc:dd MMM yyyy}";
        if (title.Length > Itinerary.TitleMaxLength)
        {
            title = title[..Itinerary.TitleMaxLength];
        }

        var successor = Itinerary.CreateCspGenerated(
            request,
            title,
            request.StartAtUtc,
            plan.Value.EndAtUtc,
            source.Version + 1);
        successor.RecordBoundaryLegs(plan.Value);
        plan.Value.Provenance?.ApplyTo(successor);
        foreach (var item in plan.Value.Items)
        {
            successor.AddItem(GeneratedItineraryItemMapper.ToEntity(
                item with { IsStayCustom = IsCustomStay(item, customStays) },
                item.IsMandatory));
        }

        dbContext.Itineraries.Add(successor);
        return Result.Success(successor);
    }

    private async Task<Dictionary<long, int>> LoadCustomStaysAsync(long itineraryId, CancellationToken cancellationToken) =>
        await dbContext.Itineraries
            .AsNoTracking()
            .Where(itinerary => itinerary.Id == itineraryId)
            .SelectMany(itinerary => itinerary.Items)
            .Where(item => item.Kind == ItineraryItemKind.Visit && item.IsStayCustom && item.PointOfInterestId != null)
            .ToDictionaryAsync(item => item.PointOfInterestId!.Value, item => item.StayDurationMinutes, cancellationToken);

    private static IReadOnlyList<GenerationCandidate> WithStays(
        IReadOnlyList<GenerationCandidate> candidates,
        IReadOnlyDictionary<long, int> stays) =>
        stays.Count == 0
            ? candidates
            : candidates
                .Select(candidate => stays.TryGetValue(candidate.Id, out var minutes)
                    ? candidate with { VisitDurationMinutes = minutes }
                    : candidate)
                .ToArray();

    private static bool IsCustomStay(GeneratedItineraryItem item, IReadOnlyDictionary<long, int> stays) =>
        item.Kind == ItineraryItemKind.Visit
        && item.PointOfInterestId is { } poiId
        && stays.ContainsKey(poiId);

    /// <summary>The rule-only score regenerate used before it had a ranking; kept for callers without one.</summary>
    private static GenerationCandidate ToRuleScoredCandidate(
        PointOfInterest poi,
        HashSet<string> preferenceTokens)
    {
        decimal preferenceScore = TravelerPreferenceScoring.CalculatePreferenceScore(poi, preferenceTokens);
        return CreateSchedulingRequestCommandHandler.ToCandidate(poi, preferenceTokens, rankingEntry: null) with
        {
            TripMateBaseScore = preferenceScore,
            EffectiveDesirabilityScore = preferenceScore,
            ScenicScoreForRanking = poi.ScenicScore,
            PhotoRatingForRanking = poi.PhotoRating,
            EstimatedVisitCostForRanking = poi.EstimatedVisitCost,
        };
    }

    public Task<Result<Itinerary>> CreateAdjustedVersionAsync(
        Itinerary source,
        SchedulingRequest request,
        IReadOnlyList<long> orderedVisitPoiIds,
        CancellationToken cancellationToken) =>
        CreateAdjustedVersionAsync(
            source,
            request,
            orderedVisitPoiIds.Select(id => new ItineraryStop(id)).ToArray(),
            cancellationToken);

    public async Task<Result<Itinerary>> CreateAdjustedVersionAsync(
        Itinerary source,
        SchedulingRequest request,
        IReadOnlyList<ItineraryStop> stops,
        CancellationToken cancellationToken)
    {
        var evaluations = await EvaluateStopVariantsAsync(request, [stops], cancellationToken);
        if (evaluations.IsFailure)
        {
            return Result.Failure<Itinerary>(evaluations.ErrorCode!, evaluations.ErrorMessage!);
        }

        var evaluation = evaluations.Value[0];
        if (evaluation.Infeasibility is not null)
        {
            if (evaluation.Infeasibility is
                { Reason: StopInfeasibilityReasons.ExceedsEndTime, OverflowMinutes: { } overflowMinutes })
            {
                // Extend by exactly the minutes needed, up to midnight; elastic compression still applies.
                var relaxedEvaluations = await EvaluateStopVariantsAsync(
                    request,
                    [stops],
                    cancellationToken,
                    availableMinutesOverride: Math.Min(
                        request.AvailableMinutes + overflowMinutes,
                        LatestReturnMinutes(request)));

                if (relaxedEvaluations.IsSuccess && relaxedEvaluations.Value[0].Plan is not null)
                {
                    evaluation = relaxedEvaluations.Value[0];
                }
                else
                {
                    return StopInfeasible(evaluation.Infeasibility);
                }
            }
            else
            {
                return StopInfeasible(evaluation.Infeasibility);
            }
        }

        if (evaluation.Plan is null)
        {
            return Result.Failure<Itinerary>(
                ItineraryErrorCodes.ConstraintsInfeasible,
                evaluation.FailureMessage ?? "The selected order cannot produce an itinerary.");
        }

        var mandatoryIds = JsonSerializer.Deserialize<long[]>(request.MandatoryPoiIdsJson) ?? [];
        var plan = evaluation.Plan;

        // UC-10 draft overflow (5.4): an added ("New") place the traveler removed is never added again, and the
        // places still marked New stay so. Spare time is filled only after an edit that freed time: a shorter stay or
        // a removed place of the traveler's own. Removing a New place frees time too, but never refills it.
        var sourceVisits = await dbContext.Itineraries
            .AsNoTracking()
            .Where(itinerary => itinerary.Id == source.Id)
            .SelectMany(itinerary => itinerary.Items)
            .Where(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId != null)
            .OrderBy(item => item.SequenceNo)
            .Select(item => new
            {
                PoiId = item.PointOfInterestId!.Value,
                item.StayDurationMinutes,
                item.AddedByFill,
                item.IsMandatory,
            })
            .ToListAsync(cancellationToken);
        var stopIds = stops.Select(stop => stop.PoiId).ToHashSet();
        var fillIds = sourceVisits
            .Where(visit => visit.AddedByFill && stopIds.Contains(visit.PoiId))
            .Select(visit => visit.PoiId)
            .ToHashSet();
        var removedFillIds = sourceVisits
            .Where(visit => visit.AddedByFill && !stopIds.Contains(visit.PoiId))
            .Select(visit => visit.PoiId)
            .ToArray();
        if (removedFillIds.Length > 0)
        {
            request.DismissFillPois(removedFillIds);
        }

        // UC-10 fill prompt: an edit that frees time asks once more, so a shorter stay or a removed place the traveler
        // chose reopens the prompt. Adding a place or removing a New one does not.
        var shorterStay = stops.Any(stop => stop.StayMinutes is { } stay
            && sourceVisits.Any(visit => visit.PoiId == stop.PoiId && visit.StayDurationMinutes > stay));
        var removedChosenPlace = sourceVisits.Any(visit => visit.IsMandatory && !stopIds.Contains(visit.PoiId));
        if (shorterStay || removedChosenPlace)
        {
            request.ReopenFillPrompt();
        }

        var title = source.Title ?? $"Generated itinerary - {request.StartAtUtc:dd MMM yyyy}";
        if (title.Length > Itinerary.TitleMaxLength)
        {
            title = title[..Itinerary.TitleMaxLength];
        }

        var successor = Itinerary.CreateCspGenerated(
            request,
            title,
            request.StartAtUtc,
            plan.EndAtUtc,
            source.Version + 1);
        successor.RecordBoundaryLegs(plan);
        // Adding a place, removing one or changing a stay leaves the remaining places in the order the solver chose,
        // so only a changed order is labelled as the traveler's own.
        var sourceIds = sourceVisits.Select(visit => visit.PoiId).ToHashSet();
        var orderUnchanged = sourceVisits.Select(visit => visit.PoiId).Where(stopIds.Contains)
            .SequenceEqual(stops.Select(stop => stop.PoiId).Where(sourceIds.Contains));
        if (orderUnchanged && source.SolverOutcome is { } sourceOutcome)
        {
            successor.RecordGenerationProvenance(
                sourceOutcome,
                source.ObjectiveMode,
                source.SearchCompleted,
                source.TimeOfDayRefined ?? false);
        }
        else
        {
            SchedulingProvenance.ForManualOrder().ApplyTo(successor);
        }

        foreach (var item in plan.Items)
        {
            successor.AddItem(GeneratedItineraryItemMapper.ToEntity(
                item with
                {
                    AddedByFill = item.Kind == ItineraryItemKind.Visit
                        && item.PointOfInterestId is { } fillId
                        && fillIds.Contains(fillId),
                },
                item.PointOfInterestId is { } poiId && mandatoryIds.Contains(poiId)));
        }

        dbContext.Itineraries.Add(successor);
        return Result.Success(successor);
    }

    /// <summary>
    /// UC-10 opt-in spare-time fill: computes read-only corridor suggestions (honoring diversity caps) when a Draft
    /// itinerary still has at least <see cref="SpareTimeFill.MinSpareMinutes"/> before <c>windowEnd</c>.
    /// </summary>
    public async Task<SpareTimeFillSuggestions> SuggestSpareTimeFillAsync(
        Itinerary itinerary,
        SchedulingRequest request,
        IReadOnlyList<ItineraryStop> stops,
        CancellationToken cancellationToken)
    {
        var windowEnd = request.StartAtUtc.AddMinutes(request.AvailableMinutes);
        var spareMinutes = itinerary.ValidToUtc.HasValue
            ? Math.Max(0, (int)Math.Floor((windowEnd - itinerary.ValidToUtc.Value).TotalMinutes))
            : 0;
        if (itinerary.Status != Itinerary.DraftStatus
            || spareMinutes < SpareTimeFill.MinSpareMinutes
            || stops.Count == 0
            || stops.Count >= AdjustItems.AdjustItineraryItemsCommand.MaxStops)
        {
            return new SpareTimeFillSuggestions(spareMinutes, []);
        }

        var mandatoryIds = JsonSerializer.Deserialize<long[]>(request.MandatoryPoiIdsJson) ?? [];
        var routeIds = stops.Select(stop => stop.PoiId)
            .Concat(request.EndPointOfInterestId.HasValue ? [request.EndPointOfInterestId.Value] : [])
            .ToArray();
        var coordinates = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(poi => routeIds.Contains(poi.Id))
            .Select(poi => new { poi.Id, poi.Latitude, poi.Longitude })
            .ToDictionaryAsync(poi => poi.Id, poi => new RoutePoint(poi.Latitude, poi.Longitude, poi.Id), cancellationToken);
        if (routeIds.Any(id => !coordinates.ContainsKey(id)))
        {
            return new SpareTimeFillSuggestions(spareMinutes, []);
        }

        var start = new RoutePoint(request.StartLatitude, request.StartLongitude);
        var end = (await TripDayEnd.ResolveAsync(dbContext, request, cancellationToken)).Point;
        RoutePoint[] route = [start, .. stops.Select(stop => coordinates[stop.PoiId]), end];
        // Only the candidate limit and the corridor are read here; the admin settings do not change them.
        var options = generationOptions ?? new SchedulingGenerationOptions();
        var keepCount = StopIds(stops).Concat(mandatoryIds).Distinct().Count();
        var limit = Math.Min(SpareTimeFill.MaxFillCandidates, options.EffectiveMaxMatrixCandidates - keepCount);
        var travelerProfile = await dbContext.TravelerProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.UserId == request.TravelerUserId, cancellationToken);
        var preferenceTokens = TravelerPreferenceScoring.ParsePreferenceTokens(travelerProfile?.InterestTagsJson);
        var lovedCategories = (weightedInputsFactory ?? new WeightedRequestInputsFactory(new PersonalParamsFactory()))
            .DeriveLovedCategories(travelerProfile);
        var existingGroupCounts = SpareTimeFill.CountDiversityGroups(
            itinerary.Items
                .Where(item => item.Kind == ItineraryItemKind.Visit && item.PointOfInterestId.HasValue)
                .Select(item => item.PointOfInterest?.Category?.Name));
        var excluded = routeIds
            .Concat(mandatoryIds)
            .Concat(request.FillDismissedPoiIds())
            .Concat(await TripDayPlaces.ReservedAsync(dbContext, request, cancellationToken))
            .ToHashSet();
        var places = await SpareTimeFill.LoadRankedCorridorPlacesAsync(
            dbContext,
            poiRankingOrchestrator,
            request.TravelerUserId,
            preferenceTokens,
            route,
            excluded,
            options.FillCorridorKm,
            limit,
            cancellationToken,
            existingGroupCounts,
            options.DiversityCaps,
            lovedCategories);
        if (places.Count == 0)
        {
            return new SpareTimeFillSuggestions(spareMinutes, []);
        }

        var context = await BuildEvaluationContextAsync(
            request,
            StopIds(stops).Concat(places.Select(poi => poi.Id)).ToArray(),
            cancellationToken);
        if (context.IsFailure)
        {
            return new SpareTimeFillSuggestions(spareMinutes, []);
        }

        var baseline = await EvaluateStopsAsync(
            context.Value.Input,
            context.Value.MandatoryIds,
            stops,
            context.Value.Routing,
            context.Value.Options,
            context.Value.ExtensionLimitMinutes,
            cancellationToken,
            allowCompression: true);
        if (baseline.Plan is not { } baselinePlan
            || (windowEnd - baselinePlan.EndAtUtc).TotalMinutes < SpareTimeFill.MinSpareMinutes)
        {
            return new SpareTimeFillSuggestions(spareMinutes, []);
        }

        var locations = context.Value.Input.Candidates.ToDictionary(candidate => candidate.Id, candidate => candidate.Location);
        var categoryByPoiId = context.Value.Input.Candidates.ToDictionary(candidate => candidate.Id, candidate => (string?)candidate.CategoryName);
        var filled = await SpareTimeFill.FillAsync(
            windowEnd,
            start,
            end,
            stops,
            baselinePlan,
            places.Select(poi => poi.Id).ToArray(),
            locations,
            AdjustItems.AdjustItineraryItemsCommand.MaxStops,
            async (trial, ct) => (await EvaluateStopsAsync(
                context.Value.Input,
                context.Value.MandatoryIds,
                trial,
                context.Value.Routing,
                context.Value.Options,
                context.Value.ExtensionLimitMinutes,
                ct,
                allowCompression: false)).Plan,
            cancellationToken,
            categoryByPoiId,
            options.DiversityCaps,
            lovedCategories,
            maxAdditions: Suggestions.GetItinerarySuggestionsQuery.MaxSuggestions);
        if (filled is null)
        {
            return new SpareTimeFillSuggestions(spareMinutes, []);
        }

        var placesById = places.ToDictionary(poi => poi.Id);
        var addedOrder = filled.AddedOrder ?? filled.AddedPoiIds.ToArray();
        var candidates = new List<SpareTimeFillCandidate>(addedOrder.Count);
        foreach (var poiId in addedOrder)
        {
            if (!placesById.TryGetValue(poiId, out var poi) || !locations.TryGetValue(poiId, out var location))
            {
                continue;
            }

            var insertIndex = SpareTimeFill.BestInsertIndex(stops, locations, start, end, location);
            var simulatedItem = filled.Plan.Items.FirstOrDefault(item => item.PointOfInterestId == poiId);
            int? detourMinutes = filled.DetourMinutesByPoiId is not null
                && filled.DetourMinutesByPoiId.TryGetValue(poiId, out var detour)
                    ? detour
                    : null;
            candidates.Add(new SpareTimeFillCandidate(
                poi,
                insertIndex,
                simulatedItem is null
                    ? poi.AverageVisitDurationMinutes
                    : (int)Math.Round((simulatedItem.PlannedDepartureUtc - simulatedItem.PlannedArrivalUtc).TotalMinutes),
                detourMinutes,
                simulatedItem?.PlannedArrivalUtc));
        }

        return new SpareTimeFillSuggestions(spareMinutes, candidates);

        static IEnumerable<long> StopIds(IReadOnlyList<ItineraryStop> list) => list.Select(stop => stop.PoiId);
    }

    public Task<Result<Itinerary>> CreateReroutedVersionAsync(
        Itinerary source,
        SchedulingRequest request,
        IReadOnlyList<ItineraryItem> keptItems,
        GeneratedItineraryPlan remainingPlan,
        int firstNewSequenceNo,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(keptItems);
        ArgumentNullException.ThrowIfNull(remainingPlan);
        if (remainingPlan.Items.Count == 0)
        {
            throw new ArgumentException("A rerouted plan needs at least one remaining item.", nameof(remainingPlan));
        }

        var highestKept = keptItems.Count == 0 ? 0 : keptItems.Max(item => item.SequenceNo);
        if (firstNewSequenceNo <= highestKept)
        {
            throw new ArgumentOutOfRangeException(
                nameof(firstNewSequenceNo),
                "New items must be numbered after every kept item.");
        }

        var mandatoryIds = JsonSerializer.Deserialize<long[]>(request.MandatoryPoiIdsJson) ?? [];
        var title = source.Title ?? $"Generated itinerary - {request.StartAtUtc:dd MMM yyyy}";
        if (title.Length > Itinerary.TitleMaxLength)
        {
            title = title[..Itinerary.TitleMaxLength];
        }

        var successor = Itinerary.CreateCspGenerated(
            request,
            title,
            source.ValidFromUtc ?? request.StartAtUtc,
            remainingPlan.EndAtUtc,
            source.Version + 1);
        successor.RecordBoundaryLegs(
            keptItems.Count > 0 ? source.InitialBoundaryLeg : remainingPlan.InitialLeg.ToDomainLeg(),
            remainingPlan.ReturnLeg.ToDomainLeg());
        RerouteProvenance.ApplyTo(successor);
        foreach (var kept in keptItems.OrderBy(item => item.SequenceNo))
        {
            successor.AddItem(kept.CopyForVersion());
        }

        // The plan numbers its items from 1; shift them so they follow the kept items (gaps are fine).
        var planItems = remainingPlan.Items.OrderBy(item => item.SequenceNo).ToArray();
        var offset = firstNewSequenceNo - planItems[0].SequenceNo;
        foreach (var item in planItems)
        {
            successor.AddItem(GeneratedItineraryItemMapper.ToEntity(
                item with { SequenceNo = item.SequenceNo + offset },
                item.PointOfInterestId is { } poiId && mandatoryIds.Contains(poiId)));
        }

        successor.Accept(nowUtc);
        dbContext.Itineraries.Add(successor);
        return Task.FromResult(Result.Success(successor));
    }

    /// <summary>
    /// The longest a trip may run after an edit: up to midnight of the starting day (UC-10 draft overflow, D7). A trip
    /// saved longer before that rule keeps its own length.
    /// </summary>
    private static int LatestReturnMinutes(SchedulingRequest request) =>
        Math.Max(
            request.AvailableMinutes,
            SpareTimeFill.MinutesUntilMidnight(
                request.StartAtUtc,
                TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId)));

    /// <summary>
    /// Schedules each ordered list of stops with the same matrix (one routing call per transport mode) and
    /// without saving anything. Used to save an adjusted version and to check suggestions before showing them.
    /// </summary>
    public async Task<Result<IReadOnlyList<StopsEvaluation>>> EvaluateStopVariantsAsync(
        SchedulingRequest request,
        IReadOnlyList<IReadOnlyList<ItineraryStop>> variants,
        CancellationToken cancellationToken,
        int? availableMinutesOverride = null,
        EvaluationAnchor? anchor = null)
    {
        // Every chosen stop of every variant stays in the matrix, so all variants share one matrix.
        var context = await BuildEvaluationContextAsync(
            request,
            variants.SelectMany(variant => variant.Select(stop => stop.PoiId)).ToArray(),
            cancellationToken,
            availableMinutesOverride,
            anchor);
        if (context.IsFailure)
        {
            return Result.Failure<IReadOnlyList<StopsEvaluation>>(context.ErrorCode!, context.ErrorMessage!);
        }

        var evaluations = new List<StopsEvaluation>(variants.Count);
        foreach (var stops in variants)
        {
            evaluations.Add(await EvaluateStopsAsync(
                context.Value.Input,
                context.Value.MandatoryIds,
                stops,
                context.Value.Routing,
                context.Value.Options,
                context.Value.ExtensionLimitMinutes,
                cancellationToken));
        }

        return Result.Success<IReadOnlyList<StopsEvaluation>>(evaluations);
    }

    private sealed record EvaluationContext(
        GenerationInput Input,
        IReadOnlyCollection<long> MandatoryIds,
        IRouteDurationProvider Routing,
        SchedulingGenerationOptions Options,
        int ExtensionLimitMinutes);

    /// <summary>The buffer and the travel times creation uses (SystemConfigs), so an edit never shifts untouched stops.</summary>
    private Task<EffectiveSchedulingSettings> ResolveSettingsAsync(
        SchedulingRequest request,
        CancellationToken cancellationToken) =>
        EffectiveSchedulingSettings.ResolveAsync(
            dbContext,
            generationOptions ?? new SchedulingGenerationOptions(),
            routeDurationProvider,
            request.TransportMode,
            cancellationToken);

    private async Task<Result<EvaluationContext>> BuildEvaluationContextAsync(
        SchedulingRequest request,
        IReadOnlyCollection<long> stopPoiIds,
        CancellationToken cancellationToken,
        int? availableMinutesOverride = null,
        EvaluationAnchor? anchor = null)
    {
        if (request.TransportMode == TransportMode.PublicTransit
            && !routeDurationProvider.SupportsTransportMode(request.TransportMode))
        {
            return Result.Failure<EvaluationContext>(
                ItineraryErrorCodes.ConstraintsInfeasible,
                UnsupportedPublicTransitMessage);
        }

        if (anchor is { AvailableMinutes: <= 0 })
        {
            return Result.Failure<EvaluationContext>(
                ItineraryErrorCodes.ConstraintsInfeasible,
                "No time is left in the trip to schedule the remaining stops.");
        }

        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId);
        var travelerProfile = await dbContext.TravelerProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.UserId == request.TravelerUserId, cancellationToken);
        var preferenceTokens = TravelerPreferenceScoring.ParsePreferenceTokens(travelerProfile?.InterestTagsJson);
        var mandatoryIds = JsonSerializer.Deserialize<long[]>(request.MandatoryPoiIdsJson) ?? [];
        var keepIds = mandatoryIds
            .Concat(stopPoiIds)
            .Distinct()
            .ToArray();
        var pois = anchor is null
            ? await LoadRelevantActivePoisAsync(request, keepIds, cancellationToken)
            : await LoadAnchoredActivePoisAsync(request, anchor, keepIds, cancellationToken);
        var endPoi = request.EndPointOfInterestId.HasValue
            ? pois.SingleOrDefault(poi => poi.Id == request.EndPointOfInterestId.Value)
            : null;
        if (request.EndPointOfInterestId.HasValue && endPoi is null)
        {
            return Result.Failure<EvaluationContext>(
                ItineraryErrorCodes.ConstraintsInfeasible,
                "The saved ending location is no longer available.");
        }

        var reservedIds = await TripDayPlaces.ReservedAsync(dbContext, request, cancellationToken);
        var candidates = LimitMatrixCandidates(pois
            .Where(PlanningPoiEligibility.IsPlanningReady)
            // UC-10 multi-day: nothing the system adds on its own comes from another day of the trip.
            .Where(poi => keepIds.Contains(poi.Id) || !reservedIds.Contains(poi.Id))
            .Where(poi => keepIds.Contains(poi.Id) || !PoiCategoryNames.IsFoodAndDrink(poi.Category?.Name))
            // A chosen stop is never lost to a radius. Other places stay within the trip's search area or, when
            // rerouting, within the Admin's rerouting radius around the affected stop.
            .Where(poi => keepIds.Contains(poi.Id) || (anchor is null
                ? GeoDistance.EquirectangularKilometers(
                    request.ExplorationLatitude,
                    request.ExplorationLongitude,
                    poi.Latitude,
                    poi.Longitude) <= request.SearchRadiusKm
                : GeoDistance.EquirectangularKilometers(
                    anchor.CandidateCenter.Latitude,
                    anchor.CandidateCenter.Longitude,
                    poi.Latitude,
                    poi.Longitude) <= anchor.CandidateRadiusKm))
            .Select(poi => new GenerationCandidate(
                poi.Id,
                poi.Name,
                new RoutePoint(poi.Latitude, poi.Longitude, poi.Id),
                poi.AverageVisitDurationMinutes,
                poi.EstimatedVisitCost,
                poi.OpeningHours
                    .Where(hour => !hour.IsClosed && hour.OpenTime.HasValue && hour.CloseTime.HasValue)
                    .Select(hour => new GenerationOpeningHours(
                        hour.DayOfWeek,
                        hour.OpenTime!.Value,
                        hour.CloseTime!.Value)).ToArray(),
                TripMateBaseScore: TravelerPreferenceScoring.CalculatePreferenceScore(
                    poi,
                    preferenceTokens),
                EffectiveDesirabilityScore: TravelerPreferenceScoring.CalculatePreferenceScore(
                    poi,
                    preferenceTokens),
                ScenicScoreForRanking: poi.ScenicScore,
                PhotoRatingForRanking: poi.PhotoRating,
                EstimatedVisitCostForRanking: poi.EstimatedVisitCost,
                PreferenceScore: TravelerPreferenceScoring.CalculatePreferenceScore(poi, preferenceTokens),
                ScenicScore: poi.ScenicScore,
                PhotoRating: poi.PhotoRating,
                CategoryName: poi.Category.Name,
                HasShelter: poi.HasShelter,
                IndoorOutdoor: poi.IndoorOutdoor,
                Tags: poi.PoiTags.Select(mapping => mapping.Tag.Name).ToArray(),
                OpeningBreaks: CreateSchedulingRequestCommandHandler.ToOpeningBreaks(poi),
                OpeningExceptions: CreateSchedulingRequestCommandHandler.ToOpeningExceptions(poi))), keepIds);
        // A fixed order schedules only the chosen stops and rest places; every other place would still be a row and a
        // column of the route matrix. Filtered after the limit, so the rest places considered stay the same.
        candidates = candidates
            .Where(candidate => keepIds.Contains(candidate.Id)
                || ItineraryScheduleEvaluator.IsQualifiedRestCandidate(candidate))
            .ToArray();
        // The pace scales every place except the mandatory ones, including a place the traveler adds while editing;
        // a typed stay still wins afterwards (EvaluateStopsAsync).
        candidates = (weightedInputsFactory ?? new WeightedRequestInputsFactory(new PersonalParamsFactory()))
            .ApplyVisitDurations(candidates, mandatoryIds, travelerProfile)
            .ToArray();
        var effectiveAvailableMinutes = anchor?.AvailableMinutes ?? availableMinutesOverride ?? request.AvailableMinutes;
        var input = new GenerationInput(
            anchor?.StartAtUtc ?? request.StartAtUtc,
            timeZone,
            anchor?.Start ?? new RoutePoint(request.StartLatitude, request.StartLongitude),
            (await TripDayEnd.ResolveAsync(dbContext, request, cancellationToken)).Point,
            effectiveAvailableMinutes,
            request.TransportMode,
            request.RestPreference,
            anchor is null ? request.BudgetVnd : anchor.RemainingBudgetVnd,
            candidates,
            mandatoryIds,
            LunchBreak: request.LunchBreak);

        // Editing stops may extend a trip up to midnight of the starting day; a trip saved longer before that rule
        // keeps its own length. Rerouting during a trip plans the time left and is not an extension.
        var extensionLimitMinutes = anchor is null
            ? LatestReturnMinutes(request)
            : SchedulingRequest.MaxAvailableMinutes;
        var effective = await ResolveSettingsAsync(request, cancellationToken);
        return Result.Success(new EvaluationContext(
            input,
            mandatoryIds,
            new MemoizingRouteDurationProvider(effective.RouteDurationProvider),
            effective.Options,
            extensionLimitMinutes));
    }

    /// <param name="allowCompression">False when the stops must fit at their full stays (filling spare time).</param>
    private async Task<StopsEvaluation> EvaluateStopsAsync(
        GenerationInput input,
        IReadOnlyCollection<long> mandatoryIds,
        IReadOnlyList<ItineraryStop> stops,
        IRouteDurationProvider sharedRouting,
        SchedulingGenerationOptions options,
        int extensionLimitMinutes,
        CancellationToken cancellationToken,
        bool allowCompression = true)
    {
        var orderedVisitPoiIds = stops.Select(stop => stop.PoiId).ToArray();
        var unavailable = await FindUnavailableStopAsync(orderedVisitPoiIds, input.Candidates, cancellationToken);
        if (unavailable is not null)
        {
            return StopsEvaluation.Breaks(unavailable);
        }

        // A mandatory place the traveler removed or replaced in this variant stops being mandatory, exactly as
        // saving the adjustment does (SchedulingRequest.KeepOnlyMandatoryPois).
        var keptMandatory = mandatoryIds.Where(orderedVisitPoiIds.Contains).ToArray();
        // UC-10 draft overflow (5.3): a stay the traveler typed is used as it is and never compressed.
        var customStays = stops
            .Where(stop => stop.StayMinutes.HasValue)
            .ToDictionary(stop => stop.PoiId, stop => stop.StayMinutes!.Value);
        input = input with
        {
            MandatoryPoiIds = keptMandatory,
            Candidates = WithStays(input.Candidates.ToArray(), customStays),
        };
        var compressibleIds = orderedVisitPoiIds.Where(id => !customStays.ContainsKey(id)).ToArray();

        var candidateLocations = input.Candidates.ToDictionary(candidate => candidate.Id, candidate => candidate.Location);
        var legs = stops.Zip(stops.Skip(1), (from, to) => (from, to))
            .Where(leg => leg.from.TransportModeToNext.HasValue)
            .ToArray();
        var routing = new MemoizingRouteDurationProvider(new LegModeRouteDurationProvider(
            sharedRouting,
            legs.Select(leg => new LegModeOverride(
                    candidateLocations[leg.from.PoiId],
                    candidateLocations[leg.to.PoiId],
                    leg.from.TransportModeToNext!.Value))
                .ToArray(),
            stops.Select(stop => candidateLocations[stop.PoiId]).ToArray()));
        var plan = await new ItineraryGenerationService(routing, options)
            .GenerateFixedOrderAsync(input, orderedVisitPoiIds, cancellationToken);
        if (plan.IsFailure && !allowCompression)
        {
            return StopsEvaluation.Failed(plan.ErrorMessage ?? "The selected order cannot produce an itinerary.");
        }

        if (plan.IsFailure)
        {
            // Tier 1: Elastic Visit Duration Compression
            var deadline = input.StartAtUtc.AddMinutes(input.AvailableMinutes);
            var relaxedInput = input with { AvailableMinutes = SchedulingRequest.MaxAvailableMinutes };
            var relaxedPlan = await new ItineraryGenerationService(routing, options)
                .GenerateFixedOrderAsync(relaxedInput, orderedVisitPoiIds, cancellationToken);

            var fullCompressedInput = ElasticVisitCompression.ApplyCompression(input, compressibleIds);
            var absorbed = false;
            if (relaxedPlan.IsSuccess && relaxedPlan.Value.EndAtUtc > deadline)
            {
                var overflowMinutes = (int)Math.Ceiling((relaxedPlan.Value.EndAtUtc - deadline).TotalMinutes);
                var proportionalInput = ElasticVisitCompression.ApplyCompression(input, compressibleIds, overflowMinutes);
                var proportionalPlan = await new ItineraryGenerationService(routing, options)
                    .GenerateFixedOrderAsync(proportionalInput, orderedVisitPoiIds, cancellationToken);

                if (proportionalPlan.IsSuccess)
                {
                    plan = proportionalPlan;
                    absorbed = true;
                }
            }

            if (!absorbed)
            {
                var fullCompressedPlan = await new ItineraryGenerationService(routing, options)
                    .GenerateFixedOrderAsync(fullCompressedInput, orderedVisitPoiIds, cancellationToken);

                if (fullCompressedPlan.IsSuccess)
                {
                    plan = fullCompressedPlan;
                    absorbed = true;
                }
            }

            if (!absorbed)
            {
                // The diagnosis applies the elastic compression itself; passing a compressed input would
                // compress twice, let every prefix fit and lose the reason.
                var explanation = await new FixedOrderDiagnosis(routing, options)
                    .ExplainAsync(input, orderedVisitPoiIds, cancellationToken, customStays.Keys.ToHashSet());
                if (explanation is null)
                {
                    return StopsEvaluation.Failed(plan.ErrorMessage ?? "The selected order cannot produce an itinerary.");
                }

                if (explanation.Reason == StopInfeasibilityReasons.ExceedsEndTime)
                {
                    // The traveler confirms extending the whole trip, so report what the whole compressed order
                    // needs; null when even the longest allowed trip is not enough.
                    var extendedPlan = await new ItineraryGenerationService(routing, options)
                        .GenerateFixedOrderAsync(
                            fullCompressedInput with { AvailableMinutes = extensionLimitMinutes },
                            orderedVisitPoiIds,
                            cancellationToken);
                    explanation = explanation with
                    {
                        OverflowMinutes = extendedPlan.IsSuccess
                            ? Math.Max(1, (int)Math.Ceiling((extendedPlan.Value.EndAtUtc - deadline).TotalMinutes))
                            : null,
                    };
                }

                return StopsEvaluation.Breaks(explanation);
            }
        }

        // Label the legs whose transport the traveler chose (their matrix cells were already swapped).
        var chosenModes = legs.ToDictionary(
            leg => (leg.from.PoiId, leg.to.PoiId),
            leg => leg.from.TransportModeToNext!.Value);
        var planItems = ChosenLegModes.Label(plan.Value.Items.OrderBy(item => item.SequenceNo).ToArray(), chosenModes)
            .Select(item => IsCustomStay(item, customStays) ? item with { IsStayCustom = true } : item)
            .ToArray();

        return StopsEvaluation.Success(plan.Value with { Items = planItems });
    }
    /// <summary>
    /// Regenerating asks for another option. Places never suggested in this series rank first,
    /// then places suggested longest ago, and the current version's places last; within a tier the
    /// usual ranking holds. The solver always prefers higher-ranked places, so each regeneration
    /// explores places not shown yet and reuses earlier ones only to fill time that is left.
    /// </summary>
    private static IEnumerable<GenerationCandidate> PreferOtherPlaces(
        IReadOnlyList<GenerationCandidate> candidates,
        IReadOnlyDictionary<long, int> lastSuggestedVersions)
    {
        if (candidates.Count == 0 || lastSuggestedVersions.Count == 0)
        {
            return candidates;
        }

        // Larger than the whole score spread, so a tier never overtakes a better one.
        var tierStep = candidates.Max(candidate => candidate.EffectiveDesirabilityScore ?? 0m)
            - candidates.Min(candidate => candidate.EffectiveDesirabilityScore ?? 0m)
            + 1m;
        return candidates.Select(candidate => lastSuggestedVersions.TryGetValue(candidate.Id, out var version)
            ? candidate with { EffectiveDesirabilityScore = (candidate.EffectiveDesirabilityScore ?? 0m) - (tierStep * version) }
            : candidate);
    }

    private static IReadOnlyList<GenerationCandidate> NormalizeEffectiveDesirabilityScores(
        IReadOnlyList<GenerationCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return candidates;
        }

        var scores = candidates
            .Select(candidate => candidate.EffectiveDesirabilityScore
                ?? candidate.TripMateBaseScore
                ?? 0.5m)
            .ToArray();
        var minimum = scores.Min();
        var maximum = scores.Max();
        // Keep the lowest regeneration tier eligible rather than assigning it zero utility.
        // This is a neutral objective baseline, not a ranking-pipeline score.
        const decimal neutralRegenerationScore = 0.5m;
        if (minimum >= neutralRegenerationScore && maximum <= 1m)
        {
            return candidates;
        }

        var range = maximum - minimum;
        return candidates
            .Select((candidate, index) => candidate with
            {
                EffectiveDesirabilityScore = range == 0m
                    ? neutralRegenerationScore
                    : neutralRegenerationScore + (scores[index] - minimum) / range * (1m - neutralRegenerationScore),
            })
            .ToArray();
    }

    private IReadOnlyList<GenerationCandidate> LimitMatrixCandidates(
        IEnumerable<GenerationCandidate> candidates,
        IReadOnlyCollection<long> mandatoryPoiIds)
    {
        var mandatoryIds = mandatoryPoiIds.ToHashSet();
        var materialized = candidates.ToArray();
        var mandatory = materialized
            .Where(candidate => mandatoryIds.Contains(candidate.Id))
            .OrderBy(candidate => candidate.Id);
        var orderedOptional = materialized
            .Where(candidate => !mandatoryIds.Contains(candidate.Id))
            .OrderByDescending(candidate => candidate.EffectiveDesirabilityScore ?? decimal.MinValue)
            .ThenByDescending(candidate => candidate.ScenicScoreForRanking ?? decimal.MinValue)
            .ThenByDescending(candidate => candidate.PhotoRatingForRanking ?? decimal.MinValue)
            .ThenBy(candidate => candidate.EstimatedVisitCostForRanking ?? decimal.MaxValue)
            .ThenBy(candidate => candidate.Id)
            .ToArray();
        int optionalCapacity = Math.Max(0, (generationOptions ?? new SchedulingGenerationOptions())
            .EffectiveMaxMatrixCandidates - mandatoryIds.Count);
        var optional = DiversityStratifiedSelector.Select(
            orderedOptional,
            optionalCapacity,
            candidate => candidate.CategoryName);
        return mandatory.Concat(optional).ToArray();
    }

    private async Task<List<PointOfInterest>> LoadRelevantActivePoisAsync(
        SchedulingRequest request,
        IReadOnlyCollection<long> chosenIds,
        CancellationToken cancellationToken)
        => await dbContext.PointsOfInterest
            .WithPlanningDetails(
                request.ExplorationLatitude,
                request.ExplorationLongitude,
                request.SearchRadiusKm,
                chosenIds,
                request.EndPointOfInterestId)
            .ToListAsync(cancellationToken);

    private async Task<List<PointOfInterest>> LoadAnchoredActivePoisAsync(
        SchedulingRequest request,
        EvaluationAnchor anchor,
        IReadOnlyCollection<long> keepIds,
        CancellationToken cancellationToken)
        => await dbContext.PointsOfInterest
            .WithPlanningDetails(
                anchor.CandidateCenter.Latitude,
                anchor.CandidateCenter.Longitude,
                anchor.CandidateRadiusKm,
                keepIds,
                request.EndPointOfInterestId)
            .ToListAsync(cancellationToken);

    private const string UnsupportedPublicTransitMessage =
        "Public transit routing is not available yet. Choose walking, motorbike, or car.";

    private static Result<Itinerary> UnsupportedPublicTransit() => Result.Failure<Itinerary>(
        ItineraryErrorCodes.ConstraintsInfeasible,
        UnsupportedPublicTransitMessage);

    private static Result<Itinerary> StopInfeasible(StopInfeasibility explanation) => Result.Failure<Itinerary>(
        ItineraryErrorCodes.StopInfeasible,
        "A selected location does not fit the itinerary.",
        explanation.ToErrorMetadata());

    /// <summary>
    /// A chosen stop that generation cannot use at all: unknown or inactive, or without known opening hours or
    /// planning data. Distance never rules out a chosen stop, so <c>OutsideRadius</c> is only the fallback for a
    /// planning-ready place that is missing from the candidates.
    /// </summary>
    private async Task<StopInfeasibility?> FindUnavailableStopAsync(
        IReadOnlyList<long> orderedVisitPoiIds,
        IEnumerable<GenerationCandidate> candidates,
        CancellationToken cancellationToken)
    {
        var candidateIds = candidates.Select(candidate => candidate.Id).ToHashSet();
        var missingIds = orderedVisitPoiIds.Where(id => !candidateIds.Contains(id)).ToArray();
        if (missingIds.Length == 0)
        {
            return null;
        }

        var missing = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Include(poi => poi.OpeningHours)
            .Include(poi => poi.OpeningBreaks)
            .Include(poi => poi.OpeningExceptions.Where(exception => exception.Date >= RecentSpecialDays.Cutoff()))
            .Where(poi => missingIds.Contains(poi.Id))
            .ToDictionaryAsync(poi => poi.Id, cancellationToken);
        var poiId = missingIds[0];
        if (!missing.TryGetValue(poiId, out var poi) || poi.Status != PointOfInterestStatus.Active)
        {
            return new StopInfeasibility(poiId, StopInfeasibilityReasons.Inactive);
        }

        return PlanningPoiEligibility.IsPlanningReady(poi)
            ? new StopInfeasibility(poiId, StopInfeasibilityReasons.OutsideRadius)
            : new StopInfeasibility(poiId, StopInfeasibilityReasons.NoOpeningHours);
    }
}