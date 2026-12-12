using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Geo;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.AdjustItems;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.RecommendationFeedback.Derived;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Diagnostics;
using TripMate.Application.Features.Scheduling.Explanation;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Scheduling.Shadow;
using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Domain.Common;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Create;

public sealed class CreateSchedulingRequestCommandHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider dateTimeProvider,
    IRouteDurationProvider routeDurationProvider,
    ISchedulingRequestLock schedulingRequestLock,
    PoiRankingOrchestrator poiRankingOrchestrator,
    SchedulingGenerationOptions? generationOptions = null,
    IItineraryExplanationProvider? explanationProvider = null,
    ItineraryExplanationExecutionOptions? explanationOptions = null,
    ILogger<CreateSchedulingRequestCommandHandler>? logger = null,
    IGenerateRateLimiter? generateRateLimiter = null,
    SchedulingReservationOptions? reservationOptions = null,
    TimeOfDayOptions? timeOfDayOptions = null,
    WeightedRequestInputsFactory? weightedInputsFactory = null,
    IShadowSchedulingRunner? shadowRunner = null,
    ShadowOptions? shadowOptions = null,
    IItineraryExplanationQueue? explanationQueue = null)
    : IRequestHandler<CreateSchedulingRequestCommand, Result<SchedulingResponseDto>>
{
    /// <summary>What traveler-facing failures say; the preview answers with the same words and codes.</summary>
    internal const string UnavailableEndPoiMessage = "The selected ending location is unavailable.";
    internal const string UnavailableMandatoryPoiMessage = "A mandatory location is unavailable.";
    internal const string UnsupportedPublicTransitMessage =
        "Public transit routing is not available yet. Choose walking, motorbike, or car.";
    internal const string RoutingUnavailableMessage = "The routing service is temporarily unavailable. Please try again.";

    private readonly SchedulingGenerationOptions _generationOptions =
        generationOptions ?? new SchedulingGenerationOptions();
    private readonly ItineraryExplanationExecutionOptions _explanationOptions =
        explanationOptions ?? new ItineraryExplanationExecutionOptions();
    private readonly SchedulingReservationOptions _reservationOptions =
        reservationOptions ?? new SchedulingReservationOptions();
    private readonly ShadowOptions _shadowOptions =
        shadowOptions ?? new ShadowOptions();
    private readonly IShadowSchedulingRunner? _shadowRunner = shadowRunner;

    public async Task<Result<SchedulingResponseDto>> Handle(
        CreateSchedulingRequestCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            return await HandleCoreAsync(command, cancellationToken);
        }
        catch (SchedulingRequestContentionException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            dbContext.ClearTrackedEntities();
            logger?.LogWarning(exception, "Scheduling DB contention exhausted its bounded recovery.");
            return Result.Failure<SchedulingResponseDto>(
                SchedulingErrorCodes.GenerationContended,
                "Itinerary generation is busy. Please retry with the same Idempotency-Key.",
                new Dictionary<string, object?> { ["retryAfterSeconds"] = 1 });
        }
    }

    private async Task<Result<SchedulingResponseDto>> HandleCoreAsync(
        CreateSchedulingRequestCommand command,
        CancellationToken cancellationToken)
    {
        var canonical = CanonicalSchedulingRequest.From(command);
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(canonical.TimeZoneId);
        var requestHash = ComputeRequestHash(canonical);
        var generationOwnerId = Guid.NewGuid();
        var rateLimitChecked = false;

        while (true)
        {
            ReservationDecision reservation = await ReserveAsync(
                canonical,
                requestHash,
                generationOwnerId,
                cancellationToken);
            dbContext.ClearTrackedEntities();

            if (reservation.Kind == ReservationDecisionKind.Replay)
            {
                return await ReplayAsync(reservation.RequestId, requestHash, cancellationToken);
            }

            if (reservation.Kind == ReservationDecisionKind.Wait)
            {
                ReservationDecision observed = await AwaitReservationAvailabilityAsync(
                    reservation.RequestId,
                    requestHash,
                    cancellationToken);
                if (observed.Kind == ReservationDecisionKind.Replay)
                {
                    return await ReplayAsync(observed.RequestId, requestHash, cancellationToken);
                }

                if (observed.Failure is not null)
                {
                    return observed.Failure;
                }

                continue;
            }

            if (reservation.Failure is not null)
            {
                return reservation.Failure;
            }

            if (!rateLimitChecked && generateRateLimiter is not null)
            {
                rateLimitChecked = true;
                GenerateRateLimitDecision rateLimit;
                try
                {
                    rateLimit = await generateRateLimiter.TryAcquireAsync(
                        canonical.TravelerUserId,
                        cancellationToken);
                }
                catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
                {
                    await TryCleanupReservationAfterRateLimitFailureAsync(
                        canonical,
                        reservation,
                        generationOwnerId,
                        ex);
                    throw;
                }

                if (!rateLimit.Allowed)
                {
                    await CleanupReservationAfterRateLimitDenialAsync(
                        canonical,
                        reservation,
                        generationOwnerId,
                        CancellationToken.None);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.Equals(
                        rateLimit.ErrorCode,
                        SchedulingErrorCodes.GenerationRateLimiterUnavailable,
                        StringComparison.Ordinal))
                    {
                        return Result.Failure<SchedulingResponseDto>(
                            SchedulingErrorCodes.GenerationRateLimiterUnavailable,
                            "Itinerary generation is temporarily unavailable. Please try again.");
                    }

                    return Result.Failure<SchedulingResponseDto>(
                        rateLimit.ErrorCode!,
                        "Too many itinerary generation requests. Please try again later.",
                        new Dictionary<string, object?>
                        {
                            ["retryAfterSeconds"] = rateLimit.RetryAfterSeconds,
                        });
                }
            }

            PoiRankingSnapshot? frozenRanking = null;
            for (var snapshotAttempt = 0; snapshotAttempt < 2; snapshotAttempt++)
            {
                var funnel = new CandidatePoolFunnelDiagnostics(
                    snapshotAttempt == 0
                        ? CandidatePoolFunnelDimensions.AttemptInitial
                        : CandidatePoolFunnelDimensions.AttemptSnapshotRetry);
                PreparedGeneration prepared;
                try
                {
                    prepared = await PrepareGenerationAsync(
                        canonical,
                        timeZone,
                        frozenRanking,
                        funnel,
                        reservation.RequestId,
                        cancellationToken);
                    frozenRanking ??= prepared.RankingSnapshot;
                }
                catch (RouteDurationProviderException ex)
                {
                    funnel.Emit(CandidatePoolFunnelDimensions.OutcomeRoutingFailure);
                    await TryReleaseReservationAfterFailureAsync(
                        canonical,
                        generationOwnerId,
                        ex);
                    logger?.LogWarning(
                        ex,
                        "Route duration provider failure provider={Provider}; operation={Operation}; category={Category}.",
                        ex.ProviderName,
                        "duration-matrix",
                        ex.FailureKind);
                    cancellationToken.ThrowIfCancellationRequested();
                    return Result.Failure<SchedulingResponseDto>(
                        SchedulingErrorCodes.RoutingProviderUnavailable,
                        RoutingUnavailableMessage);
                }
                catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
                {
                    funnel.Emit(CandidatePoolFunnelDimensions.OutcomeCancelled);
                    await TryReleaseReservationAfterFailureAsync(
                        canonical,
                        generationOwnerId,
                        ex);
                    throw;
                }
                catch (Exception ex)
                {
                    funnel.Emit(CandidatePoolFunnelDimensions.OutcomeUnexpectedFailure);
                    await TryReleaseReservationAfterFailureAsync(
                        canonical,
                        generationOwnerId,
                        ex);
                    throw;
                }

                FinalizeDecision finalized;
                try
                {
                    finalized = await FinalizeAsync(
                        canonical,
                        requestHash,
                        generationOwnerId,
                        reservation.GenerationAttempt,
                        prepared,
                        funnel,
                        snapshotAttempt == 0,
                        timeZone,
                        cancellationToken);
                }
                catch (Exception ex)
                {
                    if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
                    {
                        funnel.Emit(CandidatePoolFunnelDimensions.OutcomeCancelled);
                    }
                    else
                    {
                        funnel.Emit(CandidatePoolFunnelDimensions.OutcomeUnexpectedFailure);
                    }

                    await TryReleaseReservationAfterFailureAsync(
                        canonical,
                        generationOwnerId,
                        ex);
                    throw;
                }
                funnel.Emit(finalized.Outcome);
                dbContext.ClearTrackedEntities();

                if (finalized.Kind == FinalizeDecisionKind.RetrySnapshot)
                {
                    continue;
                }

                if (finalized.Kind == FinalizeDecisionKind.LostOwnership)
                {
                    break;
                }

                if (finalized.FreshGeneration is null)
                {
                    return finalized.Result!;
                }

                cancellationToken.ThrowIfCancellationRequested();
                return await AttachExplanationsAsync(
                    finalized.FreshGeneration,
                    prepared.ExplanationMetadata,
                    explanationProvider,
                    _explanationOptions.Enabled,
                    logger,
                    cancellationToken);
            }
        }
    }

    private async Task<T> ExecuteSchedulingTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        // Retry only DB phases. Prepared routing/ranking/solver results remain outside this callback.
        const int maximumAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await dbContext.ExecuteInSerializableTransactionAsync(operation, cancellationToken);
            }
            catch (Exception exception) when (dbContext.IsDeadlock(exception))
            {
                // The SQL transaction has been disposed/rolled back before tracking is cleared.
                dbContext.ClearTrackedEntities();
                cancellationToken.ThrowIfCancellationRequested();
                if (attempt == maximumAttempts)
                {
                    throw new SchedulingRequestContentionException(exception);
                }

                logger?.LogWarning(exception, "Retrying scheduling DB phase after deadlock. Attempt={Attempt}.", attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken);
            }
        }
    }

    private async Task<ReservationDecision> ReserveAsync(
        CanonicalSchedulingRequest canonical,
        string requestHash,
        Guid ownerId,
        CancellationToken cancellationToken) =>
        await ExecuteSchedulingTransactionAsync(async transactionCancellationToken =>
        {
            await schedulingRequestLock.AcquireAsync(
                canonical.TravelerUserId,
                canonical.IdempotencyKey,
                transactionCancellationToken);

            var request = await dbContext.SchedulingRequests.SingleOrDefaultAsync(item =>
                item.TravelerUserId == canonical.TravelerUserId
                && item.IdempotencyKey == canonical.IdempotencyKey,
                transactionCancellationToken);
            if (request is not null
                && !string.Equals(request.RequestHash, requestHash, StringComparison.Ordinal))
            {
                return ReservationDecision.Failed(Result.Failure<SchedulingResponseDto>(
                    SchedulingErrorCodes.IdempotencyKeyPayloadMismatch,
                    "The Idempotency-Key was already used with different request data."));
            }

            if (request?.Status is SchedulingRequestStatus.Completed or SchedulingRequestStatus.Failed)
            {
                return ReservationDecision.Replay(request.Id);
            }

            var now = dateTimeProvider.UtcNow;
            if (request?.Status == SchedulingRequestStatus.Processing
                && request.GenerationLeaseExpiresAtUtc > now)
            {
                return ReservationDecision.Waiting(request.Id);
            }

            var createdNew = false;
            if (request is null)
            {
                createdNew = true;
                request = SchedulingRequest.Create(
                    canonical.TravelerUserId,
                    canonical.IdempotencyKey,
                    requestHash,
                    canonical.StartAtUtc,
                    canonical.TimeZoneId,
                    canonical.StartLatitude,
                    canonical.StartLongitude,
                    canonical.ExplorationLatitude,
                    canonical.ExplorationLongitude,
                    canonical.EndPoiId,
                    canonical.ReturnToStart,
                    canonical.AvailableMinutes,
                    canonical.TransportMode,
                    canonical.SearchRadiusKm,
                    canonical.BudgetVnd,
                    JsonSerializer.Serialize(canonical.MandatoryPoiIds),
                    canonical.RestPreference,
                    now,
                    canonical.StartLocationName,
                    canonical.AllowShorterVisits,
                    canonical.LunchBreak);
                dbContext.SchedulingRequests.Add(request);
            }

            request.ClaimGeneration(ownerId, now.Add(_reservationOptions.LeaseDuration), now);
            await dbContext.SaveChangesAsync(transactionCancellationToken);
            return ReservationDecision.Owned(
                request.Id,
                request.GenerationAttempt,
                createdNew);
        }, cancellationToken);

    private async Task<ReservationDecision> AwaitReservationAvailabilityAsync(
        long requestId,
        string requestHash,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            await Task.Delay(_reservationOptions.PollInterval, cancellationToken);
            var observed = await dbContext.SchedulingRequests
                .AsNoTracking()
                .Where(request => request.Id == requestId)
                .Select(request => new ReservationObservation(
                    request.Id,
                    request.RequestHash,
                    request.Status,
                    request.GenerationLeaseExpiresAtUtc))
                .SingleOrDefaultAsync(cancellationToken);
            if (observed is null)
            {
                return ReservationDecision.Waiting(requestId);
            }

            if (!string.Equals(observed.RequestHash, requestHash, StringComparison.Ordinal))
            {
                return ReservationDecision.Failed(Result.Failure<SchedulingResponseDto>(
                    SchedulingErrorCodes.IdempotencyKeyPayloadMismatch,
                    "The Idempotency-Key was already used with different request data."));
            }

            if (observed.Status is SchedulingRequestStatus.Completed or SchedulingRequestStatus.Failed)
            {
                return ReservationDecision.Replay(observed.RequestId);
            }

            if (observed.Status == SchedulingRequestStatus.Pending
                || observed.GenerationLeaseExpiresAtUtc <= dateTimeProvider.UtcNow)
            {
                return ReservationDecision.Waiting(observed.RequestId);
            }
        }
    }

    private async Task<PreparedGeneration> PrepareGenerationAsync(
        CanonicalSchedulingRequest canonical,
        TimeZoneInfo timeZone,
        PoiRankingSnapshot? frozenRanking,
        CandidatePoolFunnelDiagnostics funnel,
        long requestId,
        CancellationToken cancellationToken)
    {
        var travelerProfile = await dbContext.TravelerProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.UserId == canonical.TravelerUserId, cancellationToken);
        var travelerInterestTags = travelerProfile?.InterestTagsJson;
        var preferenceTokens = TravelerPreferenceScoring.ParsePreferenceTokens(travelerInterestTags);
        var activePois = await LoadRelevantActivePoisAsync(canonical, cancellationToken);
        var snapshotData = SchedulingGenerationSnapshot.CaptureData(travelerInterestTags, activePois);
        var snapshot = SchedulingGenerationSnapshot.Create(snapshotData);
        var explanationMetadata = activePois.ToFrozenDictionary(
            poi => poi.Id,
            poi => new ExplanationPoiMetadata(
                poi.Name,
                poi.Category?.Name,
                poi.PoiTags.Select(mapping => mapping.Tag.Name).ToArray()));
        var endPoi = canonical.EndPoiId.HasValue
            ? activePois.SingleOrDefault(poi => poi.Id == canonical.EndPoiId.Value)
            : null;
        if (canonical.EndPoiId.HasValue && endPoi is null)
        {
            return PreparedGeneration.Infeasible(
                snapshot.Hash,
                preferenceTokens,
                explanationMetadata,
                UnavailableEndPoiMessage);
        }

        var accommodationPoiIds = await PlanningPoiEligibility.AccommodationPoiIdsAsync(dbContext, cancellationToken);
        var activePoisById = activePois.ToDictionary(poi => poi.Id);
        var blockedReasons = canonical.MandatoryPoiIds
            .Select(id => PlanningPoiEligibility.ChosenPlaceBlockReason(
                activePoisById.GetValueOrDefault(id),
                accommodationPoiIds,
                id))
            .OfType<string>()
            .ToArray();
        if (blockedReasons.Contains(StopInfeasibilityReasons.Accommodation))
            return PreparedGeneration.Infeasible(snapshot.Hash, preferenceTokens, explanationMetadata,
                "Cơ sở lưu trú chỉ có thể dùng làm điểm xuất phát.");
        if (blockedReasons.Length > 0)
        {
            return PreparedGeneration.Infeasible(
                snapshot.Hash,
                preferenceTokens,
                explanationMetadata,
                UnavailableMandatoryPoiMessage);
        }

        // The search radius only bounds what the system suggests; a place the traveler chose is never too far.
        var selectablePois = activePois
            .Where(PlanningPoiEligibility.IsPlanningReady)
            .Where(poi => PlanningPoiEligibility.IsAutoSchedulable(poi, accommodationPoiIds) || canonical.MandatoryPoiIds.Contains(poi.Id))
            .Where(poi => canonical.MandatoryPoiIds.Contains(poi.Id) || GeoDistance.EquirectangularKilometers(
                canonical.ExplorationLatitude,
                canonical.ExplorationLongitude,
                poi.Latitude,
                poi.Longitude) <= canonical.SearchRadiusKm)
            .ToArray();

        if (selectablePois.Length == 0)
        {
            return PreparedGeneration.Infeasible(
                snapshot.Hash,
                preferenceTokens,
                explanationMetadata,
                "No selectable locations were found in the selected area.");
        }

        if (canonical.TransportMode == TransportMode.PublicTransit
            && !routeDurationProvider.SupportsTransportMode(canonical.TransportMode))
        {
            return PreparedGeneration.Infeasible(
                snapshot.Hash,
                preferenceTokens,
                explanationMetadata,
                UnsupportedPublicTransitMessage);
        }

        var mandatoryIds = canonical.MandatoryPoiIds.ToHashSet();
        var optionalCandidates = selectablePois
            .Where(poi => !mandatoryIds.Contains(poi.Id))
            .Select(poi => PoiRankingInputCandidate.From(
                poi,
                canonical.ExplorationLatitude,
                canonical.ExplorationLongitude))
            .ToArray();
        funnel.SetEligibleOptional(optionalCandidates.Length);
        long rankingStartedAt = Stopwatch.GetTimestamp();
        var ranking = frozenRanking
            ?? await poiRankingOrchestrator.BuildRankingAsync(
                new PoiRankingInput(canonical.TravelerUserId, preferenceTokens, optionalCandidates),
                cancellationToken);
        var snapshotBehaviorAggregation = frozenRanking is null
            ? ranking.BehaviorAggregation
            : await LoadBehaviorAggregationAsync(canonical, activePois, accommodationPoiIds, cancellationToken);
        funnel.RecordStageDuration(
            CandidatePoolFunnelDimensions.StageRanking,
            Stopwatch.GetElapsedTime(rankingStartedAt));
        funnel.SetProviderPool(ranking.ProviderPoolPoiIds.Count);
        snapshot = SchedulingGenerationSnapshot.Capture(snapshotData, snapshotBehaviorAggregation);
        var poolBoundSelectablePois = selectablePois
            .Where(poi => mandatoryIds.Contains(poi.Id) || ranking.ProviderPoolPoiIds.Contains(poi.Id))
            .ToArray();
        var optionalRankingEntries = poolBoundSelectablePois
            .Where(poi => !mandatoryIds.Contains(poi.Id))
            .ToDictionary(poi => poi.Id, poi => GetRequiredRankingEntry(ranking, poi.Id));
        // The admin's algorithm parameters apply to the whole run; the preview resolves them the same way.
        var effective = await EffectiveSchedulingSettings.ResolveAsync(
            dbContext,
            _generationOptions,
            routeDurationProvider,
            canonical.TransportMode,
            cancellationToken);
        var effectiveGenerationOptions = effective.Options;
        long selectionStartedAt = Stopwatch.GetTimestamp();
        var matrixCandidates = SelectMatrixCandidates(
            poolBoundSelectablePois,
            canonical.MandatoryPoiIds,
            optionalRankingEntries,
            funnel,
            canonical.TransportMode.ToString().ToLowerInvariant(),
            effectiveGenerationOptions.EffectiveMaxMatrixCandidates);
        funnel.RecordStageDuration(
            CandidatePoolFunnelDimensions.StageSelection,
            Stopwatch.GetElapsedTime(selectionStartedAt));
        var inputsFactory = weightedInputsFactory ?? new WeightedRequestInputsFactory(new PersonalParamsFactory());
        var lovedCategories = inputsFactory.DeriveLovedCategories(travelerProfile);
        var input = BuildInput(
            canonical,
            timeZone,
            endPoi,
            matrixCandidates.Select(poi => ToCandidate(
                poi,
                preferenceTokens,
                mandatoryIds.Contains(poi.Id) ? null : optionalRankingEntries[poi.Id])).ToArray(),
            lovedCategories);
        long generationStartedAt = Stopwatch.GetTimestamp();
        // One speed-adjusted, memoized routing serves the shortening, generation and the time-of-day refinement.
        var measuredRouteProvider = new MemoizingRouteDurationProvider(new FunnelMeasuringRouteDurationProvider(
            effective.RouteDurationProvider,
            funnel));

        WeightedRequestInputs? weightedInputs = null;
        if (effectiveGenerationOptions.Csp.Mode == ObjectiveMode.WeightedUtility)
        {
            weightedInputs = inputsFactory.Create(input.Candidates, travelerProfile, input, ranking.OutcomeCategory);
        }

        Result<GeneratedItineraryPlan> plan;
        var isOvertimeDraft = false;
        try
        {
            if (canonical.AllowShorterVisits)
            {
                input = await ShorterVisitFitter.ShortenChosenAsync(
                    input,
                    measuredRouteProvider,
                    effectiveGenerationOptions,
                    cancellationToken);
            }

            plan = await new ItineraryGenerationService(measuredRouteProvider, effectiveGenerationOptions)
                .GenerateAsync(input, weightedInputs, cancellationToken);

            // UC-10 draft overflow (5.1): chosen places that need more time than the window still give a draft
            // that the traveler adjusts, up to midnight, instead of an error.
            if (plan.IsFailure && plan.ErrorCode != SchedulingErrorCodes.GenerationTimedOut)
            {
                var overtime = await OvertimeDraft.TryPlanAsync(
                    input,
                    measuredRouteProvider,
                    effectiveGenerationOptions,
                    cancellationToken);
                if (overtime is not null)
                {
                    isOvertimeDraft = true;
                    plan = Result.Success(await FillOvertimeDraftAsync(
                        canonical,
                        input,
                        overtime,
                        preferenceTokens,
                        measuredRouteProvider,
                        effectiveGenerationOptions,
                        cancellationToken));
                }
            }
        }
        catch (RouteDurationProviderException ex) when (
            canonical.TransportMode == TransportMode.PublicTransit
            && ex.FailureKind == RouteDurationProviderFailureKind.UnsupportedMode)
        {
            return PreparedGeneration.Infeasible(
                snapshot.Hash,
                preferenceTokens,
                explanationMetadata,
                UnsupportedPublicTransitMessage,
                ranking);
        }
        // An over-time draft keeps the order it was planned in: the time-of-day pass works inside the window.
        if (plan.IsSuccess && !isOvertimeDraft)
        {
            // REVIEW2 D10 option A: reorder for the time of day when the trip stays at most a few minutes longer.
            plan = Result.Success(await new TimeOfDayRefiner(
                    measuredRouteProvider,
                    effectiveGenerationOptions,
                    timeOfDayOptions ?? new TimeOfDayOptions())
                .RefineAsync(input, plan.Value, TimeOfDayTraitsFactory.From(matrixCandidates), cancellationToken));

            if (effectiveGenerationOptions.Csp.Mode == ObjectiveMode.Lexicographic
                && _shadowOptions.Enabled
                && ShouldSampleShadow(requestId, _shadowOptions.SampleRate)
                && _shadowRunner is not null)
            {
                var routePoints = new List<RoutePoint> { input.Start };
                routePoints.AddRange(input.Candidates.Select(candidate => candidate.Location));
                routePoints.Add(input.End);
                var routeMatrix = await measuredRouteProvider.GetMatrixAsync(
                    routePoints,
                    input.TransportMode,
                    cancellationToken);
                _shadowRunner.Enqueue(new ShadowWorkItem(
                    requestId,
                    input,
                    routeMatrix,
                    effectiveGenerationOptions,
                    travelerProfile,
                    ranking.OutcomeCategory,
                    plan.Value));
            }
        }

        funnel.RecordStageDuration(
            CandidatePoolFunnelDimensions.StageGeneration,
            Stopwatch.GetElapsedTime(generationStartedAt));
        if (plan.IsSuccess)
        {
            funnel.SetPlanCounts(
                plan.Value.Items.Count(item =>
                    item.Kind == ItineraryItemKind.Visit
                    && item.PointOfInterestId.HasValue
                    && !mandatoryIds.Contains(item.PointOfInterestId.Value)),
                plan.Value.Items.Count(item =>
                    item.Kind == ItineraryItemKind.Rest
                    && item.PointOfInterestId.HasValue
                    && !mandatoryIds.Contains(item.PointOfInterestId.Value)));
        }

        return plan.IsFailure
            ? PreparedGeneration.Infeasible(
                snapshot.Hash,
                preferenceTokens,
                explanationMetadata,
                plan.ErrorMessage ?? "The selected constraints cannot produce an itinerary.",
                ranking,
                plan.ErrorCode == SchedulingErrorCodes.GenerationTimedOut
                    ? SchedulingErrorCodes.GenerationTimedOut
                    : SchedulingErrorCodes.ConstraintsInfeasible)
            : PreparedGeneration.Successful(
                snapshot.Hash,
                preferenceTokens,
                explanationMetadata,
                plan.Value,
                ranking);
    }

    /// <summary>
    /// UC-10 draft overflow (5.4): a draft that left places out may end well before the window; its spare time is
    /// filled with places along the route, as after an edit.
    /// </summary>
    private async Task<GeneratedItineraryPlan> FillOvertimeDraftAsync(
        CanonicalSchedulingRequest canonical,
        GenerationInput input,
        OvertimeDraft.Outcome overtime,
        HashSet<string> preferenceTokens,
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
        var chosen = input.Candidates.Where(candidate => stops.Any(stop => stop.PoiId == candidate.Id)).ToArray();
        RoutePoint[] route =
        [
            input.Start,
            .. stops.Select(stop => chosen.Single(candidate => candidate.Id == stop.PoiId).Location),
            input.End,
        ];
        var places = await SpareTimeFill.LoadRankedCorridorPlacesAsync(
            dbContext,
            poiRankingOrchestrator,
            canonical.TravelerUserId,
            preferenceTokens,
            route,
            input.MandatoryPoiIds.Concat(canonical.EndPoiId.HasValue ? [canonical.EndPoiId.Value] : []).ToHashSet(),
            options.FillCorridorKm,
            Math.Min(SpareTimeFill.MaxFillCandidates, options.EffectiveMaxMatrixCandidates - chosen.Length),
            cancellationToken);
        if (places.Count == 0)
        {
            return overtime.Plan;
        }

        var fillInput = input with
        {
            Candidates = [.. chosen, .. places.Select(poi => ToCandidate(poi, preferenceTokens, rankingEntry: null))],
            MandatoryPoiIds = stops.Select(stop => stop.PoiId).ToArray(),
        };
        var generation = new ItineraryGenerationService(routing, options);
        var filled = await SpareTimeFill.FillAsync(
            windowEnd,
            input.Start,
            input.End,
            stops,
            overtime.Plan,
            places.Select(poi => poi.Id).ToArray(),
            fillInput.Candidates.ToDictionary(candidate => candidate.Id, candidate => candidate.Location),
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

    private async Task<FinalizeDecision> FinalizeAsync(
        CanonicalSchedulingRequest canonical,
        string requestHash,
        Guid ownerId,
        int generationAttempt,
        PreparedGeneration prepared,
        CandidatePoolFunnelDiagnostics funnel,
        bool mayRetrySnapshot,
        TimeZoneInfo timeZone,
        CancellationToken cancellationToken)
    {
        dbContext.ClearTrackedEntities();
        return await ExecuteSchedulingTransactionAsync(async transactionCancellationToken =>
        {
            await schedulingRequestLock.AcquireAsync(
                canonical.TravelerUserId,
                canonical.IdempotencyKey,
                transactionCancellationToken);
            var request = await dbContext.SchedulingRequests.SingleAsync(item =>
                item.TravelerUserId == canonical.TravelerUserId
                && item.IdempotencyKey == canonical.IdempotencyKey,
                transactionCancellationToken);
            var now = dateTimeProvider.UtcNow;
            if (!string.Equals(request.RequestHash, requestHash, StringComparison.Ordinal)
                || request.Status != SchedulingRequestStatus.Processing
                || request.GenerationOwnerId != ownerId
                || request.GenerationAttempt != generationAttempt
                || request.GenerationLeaseExpiresAtUtc <= now)
            {
                return FinalizeDecision.LostOwnership(
                    CandidatePoolFunnelDimensions.OutcomeLostOwnership);
            }

            var travelerInterestTags = await dbContext.TravelerProfiles
                .AsNoTracking()
                .Where(profile => profile.UserId == canonical.TravelerUserId)
                .Select(profile => profile.InterestTagsJson)
                .SingleOrDefaultAsync(transactionCancellationToken);
            var activePois = await LoadRelevantActivePoisAsync(
                canonical,
                transactionCancellationToken);
            var accommodationPoiIds = await PlanningPoiEligibility.AccommodationPoiIdsAsync(
                dbContext,
                transactionCancellationToken);
            long observationStartedAt = Stopwatch.GetTimestamp();
            var mandatoryIds = canonical.MandatoryPoiIds.ToHashSet();
            HashSet<long> authoritativeValidIds = activePois
                .Where(PlanningPoiEligibility.IsPlanningReady)
                .Where(poi => PlanningPoiEligibility.IsAutoSchedulable(poi, accommodationPoiIds))
                .Where(poi => GeoDistance.EquirectangularKilometers(
                    canonical.ExplorationLatitude,
                    canonical.ExplorationLongitude,
                    poi.Latitude,
                    poi.Longitude) <= canonical.SearchRadiusKm)
                .Where(poi => !mandatoryIds.Contains(poi.Id))
                .Select(poi => poi.Id)
                .ToHashSet();
            funnel.SetFinalizeValidFrozenPool(
                prepared.RankingSnapshot?.ProviderPoolPoiIds.Count(authoritativeValidIds.Contains)
                    ?? 0);
            funnel.RecordStageDuration(
                CandidatePoolFunnelDimensions.StageFinalizeObservation,
                Stopwatch.GetElapsedTime(observationStartedAt));
            PersonalBehaviorAggregation? behaviorAggregation = null;
            if (prepared.BehaviorWasUsed)
            {
                behaviorAggregation = await LoadBehaviorAggregationAsync(
                    canonical,
                    activePois,
                    accommodationPoiIds,
                    transactionCancellationToken);
            }

            var authoritativeSnapshot = SchedulingGenerationSnapshot.Capture(
                travelerInterestTags,
                activePois,
                behaviorAggregation);
            if (!string.Equals(authoritativeSnapshot.Hash, prepared.SnapshotHash, StringComparison.Ordinal))
            {
                if (mayRetrySnapshot)
                {
                    request.RenewGenerationLease(
                        ownerId,
                        now.Add(_reservationOptions.LeaseDuration),
                        now);
                    await dbContext.SaveChangesAsync(transactionCancellationToken);
                    return FinalizeDecision.RetrySnapshot(
                        CandidatePoolFunnelDimensions.OutcomeSnapshotMismatchRetryable);
                }

                request.ReleaseGeneration(ownerId, now);
                await dbContext.SaveChangesAsync(transactionCancellationToken);
                return FinalizeDecision.Completed(Result.Failure<SchedulingResponseDto>(
                    SchedulingErrorCodes.GenerationTemporarilyUnavailable,
                    "Planning data changed while the itinerary was generated. Please try again."),
                    CandidatePoolFunnelDimensions.OutcomeSnapshotMismatchTerminal);
            }

            if (prepared.Plan is null
                && string.Equals(prepared.FailureCode, SchedulingErrorCodes.GenerationTimedOut, StringComparison.Ordinal))
            {
                // A timeout is not a result: release the request so the same idempotency key generates again (ADR-002, G2).
                request.ReleaseGeneration(ownerId, now);
                await dbContext.SaveChangesAsync(transactionCancellationToken);
                return FinalizeDecision.Completed(
                    Result.Failure<SchedulingResponseDto>(
                        SchedulingErrorCodes.GenerationTimedOut,
                        prepared.FailureMessage!),
                    CandidatePoolFunnelDimensions.OutcomeGenerationTimeout);
            }

            if (prepared.Plan is null)
            {
                request.FailGeneration(
                    ownerId,
                    prepared.FailureCode ?? SchedulingErrorCodes.ConstraintsInfeasible,
                    prepared.FailureMessage!,
                    now);
                await dbContext.SaveChangesAsync(transactionCancellationToken);
                return FinalizeDecision.Completed(
                    Result.Failure<SchedulingResponseDto>(
                        prepared.FailureCode ?? SchedulingErrorCodes.ConstraintsInfeasible,
                        prepared.FailureMessage!),
                    CandidatePoolFunnelDimensions.OutcomeInfeasible);
            }

            var itinerary = Itinerary.CreateCspGenerated(
                request,
                $"Generated itinerary - {TimeZoneInfo.ConvertTime(canonical.StartAtUtc, timeZone):dd MMM yyyy}",
                canonical.StartAtUtc,
                prepared.Plan.EndAtUtc);
            itinerary.RecordBoundaryLegs(prepared.Plan);
            prepared.Plan.Provenance?.ApplyTo(itinerary);
            foreach (var item in prepared.Plan.Items)
            {
                itinerary.AddItem(GeneratedItineraryItemMapper.ToEntity(item, item.IsMandatory));
            }

            request.CompleteGeneration(ownerId, now);
            dbContext.Itineraries.Add(itinerary);
            await dbContext.SaveChangesAsync(transactionCancellationToken);
            // UC-10 item 6 (D6): a POI the traveler insisted on is a weak Like; recorded after the mandatory POIs
            // were validated, so the signal never blocks the generation.
            await new DerivedBehaviorSignalRecorder(dbContext, logger).RecordMandatoryAsync(
                canonical.TravelerUserId,
                request.Id,
                canonical.MandatoryPoiIds,
                now,
                transactionCancellationToken);
            var fresh = new FreshGenerationContext(
                request,
                itinerary,
                prepared.Plan,
                prepared.PreferenceTokens,
                prepared.ExplanationMetadata);
            return FinalizeDecision.Completed(
                Result.Success(ToResponse(request, itinerary, prepared.Plan, prepared.ExplanationMetadata)),
                CandidatePoolFunnelDimensions.OutcomeSuccess,
                fresh);
        }, cancellationToken);
    }

    private async Task ReleaseReservationAsync(
        CanonicalSchedulingRequest canonical,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        dbContext.ClearTrackedEntities();
        await ExecuteSchedulingTransactionAsync(async transactionCancellationToken =>
        {
            await schedulingRequestLock.AcquireAsync(
                canonical.TravelerUserId,
                canonical.IdempotencyKey,
                transactionCancellationToken);
            var request = await dbContext.SchedulingRequests.SingleOrDefaultAsync(item =>
                item.TravelerUserId == canonical.TravelerUserId
                && item.IdempotencyKey == canonical.IdempotencyKey,
                transactionCancellationToken);
            var now = dateTimeProvider.UtcNow;
            if (request?.Status == SchedulingRequestStatus.Processing
                && request.GenerationOwnerId == ownerId
                && request.GenerationLeaseExpiresAtUtc > now)
            {
                request.ReleaseGeneration(ownerId, now);
                await dbContext.SaveChangesAsync(transactionCancellationToken);
            }

            return true;
        }, cancellationToken);
        dbContext.ClearTrackedEntities();
    }

    private async Task CleanupReservationAfterRateLimitDenialAsync(
        CanonicalSchedulingRequest canonical,
        ReservationDecision reservation,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        if (!reservation.CreatedNew)
        {
            await ReleaseReservationAsync(canonical, ownerId, cancellationToken);
            return;
        }

        dbContext.ClearTrackedEntities();
        await ExecuteSchedulingTransactionAsync(async transactionCancellationToken =>
        {
            await schedulingRequestLock.AcquireAsync(
                canonical.TravelerUserId,
                canonical.IdempotencyKey,
                transactionCancellationToken);
            var request = await dbContext.SchedulingRequests.SingleOrDefaultAsync(item =>
                item.Id == reservation.RequestId
                && item.TravelerUserId == canonical.TravelerUserId
                && item.IdempotencyKey == canonical.IdempotencyKey,
                transactionCancellationToken);
            var now = dateTimeProvider.UtcNow;
            if (request?.Status == SchedulingRequestStatus.Processing
                && request.GenerationOwnerId == ownerId
                && request.GenerationLeaseExpiresAtUtc > now
                && request.GenerationAttempt == reservation.GenerationAttempt)
            {
                dbContext.SchedulingRequests.Remove(request);
                await dbContext.SaveChangesAsync(transactionCancellationToken);
            }

            return true;
        }, cancellationToken);
        dbContext.ClearTrackedEntities();
    }

    private async Task TryCleanupReservationAfterRateLimitFailureAsync(
        CanonicalSchedulingRequest canonical,
        ReservationDecision reservation,
        Guid ownerId,
        Exception originalException)
    {
        try
        {
            await CleanupReservationAfterRateLimitDenialAsync(
                canonical,
                reservation,
                ownerId,
                CancellationToken.None);
        }
        catch (Exception cleanupException)
        {
            dbContext.ClearTrackedEntities();
            logger?.LogWarning(
                cleanupException,
                "Failed to clean up scheduling reservation after rate limiter failure. OriginalExceptionType={OriginalExceptionType}.",
                originalException.GetType().Name);
        }
    }

    private async Task TryReleaseReservationAfterFailureAsync(
        CanonicalSchedulingRequest canonical,
        Guid ownerId,
        Exception originalException)
    {
        try
        {
            await ReleaseReservationAsync(canonical, ownerId, CancellationToken.None);
        }
        catch (Exception releaseException)
        {
            dbContext.ClearTrackedEntities();
            logger?.LogWarning(
                releaseException,
                "Failed to release scheduling generation reservation after generation failure. OriginalExceptionType={OriginalExceptionType}.",
                originalException.GetType().Name);
        }
    }

    private async Task<PersonalBehaviorAggregation> LoadBehaviorAggregationAsync(
        CanonicalSchedulingRequest canonical,
        IReadOnlyCollection<PointOfInterest> activePois,
        IReadOnlySet<long> accommodationPoiIds,
        CancellationToken cancellationToken)
    {
        var mandatoryIds = canonical.MandatoryPoiIds.ToHashSet();
        var behaviorCandidates = activePois
            .Where(PlanningPoiEligibility.IsPlanningReady)
            .Where(poi => PlanningPoiEligibility.IsAutoSchedulable(poi, accommodationPoiIds))
            .Where(poi => GeoDistance.EquirectangularKilometers(
                canonical.ExplorationLatitude,
                canonical.ExplorationLongitude,
                poi.Latitude,
                poi.Longitude) <= canonical.SearchRadiusKm)
            .Where(poi => !mandatoryIds.Contains(poi.Id))
            .ToArray();
        return await new PersonalBehaviorFeatureAggregator(dbContext)
            .AggregateAsync(
                canonical.TravelerUserId,
                behaviorCandidates.Select(poi => poi.Id).ToArray(),
                behaviorCandidates.Select(poi => poi.CategoryId).Distinct().ToArray(),
                cancellationToken);
    }

    private async Task<List<PointOfInterest>> LoadRelevantActivePoisAsync(
        CanonicalSchedulingRequest canonical,
        CancellationToken cancellationToken)
        => await dbContext.PointsOfInterest
            .WithPlanningDetails(
                canonical.ExplorationLatitude,
                canonical.ExplorationLongitude,
                canonical.SearchRadiusKm,
                canonical.MandatoryPoiIds,
                canonical.EndPoiId)
            .ToListAsync(cancellationToken);

    private async Task<Result<SchedulingResponseDto>> AttachExplanationsAsync(
        FreshGenerationContext generation,
        IReadOnlyDictionary<long, ExplanationPoiMetadata> metadataByPoiId,
        IItineraryExplanationProvider? provider,
        bool providerEnabled,
        ILogger<CreateSchedulingRequestCommandHandler>? logger,
        CancellationToken cancellationToken)
    {
        ItineraryExplanationInput input = ItineraryExplanationInput.Create(
            generation.Plan,
            metadataByPoiId,
            generation.PreferenceTokens,
            generation.SchedulingRequest.StartAtUtc,
            generation.SchedulingRequest.TimeZoneId);
        IReadOnlyDictionary<int, string> explanations = BuildFallback(input);
        string outcome = ItineraryExplanationOutcomes.ProviderSkipped;
        bool fallbackUsed = true;
        bool timedOut = false;
        long startedAt = Stopwatch.GetTimestamp();

        // Background mode (specs/UC-10-background-explanation-spec.md, B1): the request never waits for the AI.
        // It saves the template sentences and hands the itinerary to the waiting list further down.
        bool backgroundMode = providerEnabled && _explanationOptions.BackgroundEnabled;

        if (providerEnabled && provider is not null && !backgroundMode)
        {
            using var providerCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            providerCancellation.CancelAfter(_explanationOptions.OverallTimeout);

            try
            {
                Result<ItineraryExplanationResult> providerResult = await provider.ExplainAsync(
                    input,
                    providerCancellation.Token);
                if (providerResult.IsSuccess
                    && ItineraryExplanationValidator.TryValidate(
                        input,
                        providerResult.Value,
                        out IReadOnlyDictionary<int, string> validated))
                {
                    explanations = validated;
                    outcome = "success";
                    fallbackUsed = false;
                }
                else
                {
                    outcome = providerResult.IsFailure
                        ? MapExplanationOutcome(providerResult.ErrorCode)
                        : "invalid-response";
                    if (providerResult.ErrorCode == ExplanationProviderErrorCodes.Timeout)
                    {
                        timedOut = true;
                    }
                }
            }
            catch (OperationCanceledException) when (
                !cancellationToken.IsCancellationRequested
                && providerCancellation.IsCancellationRequested)
            {
                outcome = "timeout";
                timedOut = true;
            }
        }

        if (!backgroundMode)
        {
            LogExplanationOutcome(
                logger,
                provider,
                providerEnabled,
                input.Items.Count,
                Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                outcome,
                fallbackUsed,
                timedOut);
        }

        // Background mode: what the worker needs to recognize each item later (B4). Stays null when the template
        // sentences could not be saved, because the worker would then have nothing to compare against.
        ItineraryExplanationJobItem[]? savedTemplates = null;
        try
        {
            ItineraryItem[] persistedItems = await dbContext.ItineraryItems
                .Where(item => item.ItineraryId == generation.Itinerary.Id)
                .ToArrayAsync(cancellationToken);
            foreach (ItineraryItem item in persistedItems)
            {
                item.AttachFriendlyExplanation(explanations[item.SequenceNo]);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            if (backgroundMode)
            {
                savedTemplates = persistedItems
                    .Where(item => item.FriendlyExplanation is not null)
                    .OrderBy(item => item.SequenceNo)
                    .Select(item => new ItineraryExplanationJobItem(
                        item.Id,
                        item.SequenceNo,
                        item.FriendlyExplanation!))
                    .ToArray();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            dbContext.ClearTrackedEntities();
            LogExplanationOutcome(
                logger,
                provider,
                providerEnabled,
                input.Items.Count,
                Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                ItineraryExplanationOutcomes.PersistenceFailed,
                fallbackUsed,
                timedOut);
        }

        bool explanationPending = false;
        if (backgroundMode && savedTemplates is not null)
        {
            // Without a waiting list there is nobody to ask later: the templates stay, as if the provider were off.
            if (explanationQueue is not null)
            {
                explanationPending = explanationQueue.TryEnqueue(
                    new ItineraryExplanationJob(generation.Itinerary.Id, input, savedTemplates));
                outcome = explanationPending
                    ? ItineraryExplanationOutcomes.Queued
                    : ItineraryExplanationOutcomes.QueueFull;
            }

            LogExplanationOutcome(
                logger,
                provider,
                providerEnabled,
                input.Items.Count,
                Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                outcome,
                fallbackUsed,
                timedOut);
        }

        return Result.Success(ToResponse(
            generation.SchedulingRequest,
            generation.Itinerary,
            generation.Plan,
            generation.PoiMetadata,
            explanations) with
        {
            ExplanationPending = explanationPending,
        });
    }

    private static IReadOnlyDictionary<int, string> BuildFallback(
        ItineraryExplanationInput input) =>
        input.Items.ToFrozenDictionary(
            item => item.SequenceNo,
            ItineraryExplanationFallback.Resolve);

    private static string MapExplanationOutcome(string? errorCode) =>
        ItineraryExplanationOutcomes.FromErrorCode(errorCode);

    private static void LogExplanationOutcome(
        ILogger<CreateSchedulingRequestCommandHandler>? logger,
        IItineraryExplanationProvider? provider,
        bool enabled,
        int itemCount,
        double latencyMs,
        string outcome,
        bool fallbackUsed,
        bool timedOut)
    {
        if (logger is null)
        {
            return;
        }

        string providerName = provider?.GetType().Name ?? "none";
        if (outcome is ItineraryExplanationOutcomes.Success
            or ItineraryExplanationOutcomes.ProviderSkipped
            or ItineraryExplanationOutcomes.Queued)
        {
            logger.LogInformation(
                "Itinerary explanation provider={Provider}; enabled={Enabled}; itemCount={ItemCount}; latencyMs={LatencyMs:F0}; outcome={Outcome}; fallbackUsed={FallbackUsed}; timedOut={TimedOut}.",
                providerName,
                enabled,
                itemCount,
                latencyMs,
                outcome,
                fallbackUsed,
                timedOut);
            return;
        }

        logger.LogWarning(
            "Itinerary explanation provider={Provider}; enabled={Enabled}; itemCount={ItemCount}; latencyMs={LatencyMs:F0}; outcome={Outcome}; fallbackUsed={FallbackUsed}; timedOut={TimedOut}.",
            providerName,
            enabled,
            itemCount,
            latencyMs,
            outcome,
            fallbackUsed,
            timedOut);
    }

    private async Task<Result<SchedulingResponseDto>> ReplayAsync(
        long schedulingRequestId,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var previousRequest = await dbContext.SchedulingRequests
            .AsNoTracking()
            .SingleAsync(item => item.Id == schedulingRequestId, cancellationToken);
        if (!string.Equals(previousRequest.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return Result.Failure<SchedulingResponseDto>(
                SchedulingErrorCodes.IdempotencyKeyPayloadMismatch,
                "The Idempotency-Key was already used with different request data.");
        }

        if (previousRequest.Status == SchedulingRequestStatus.Failed)
        {
            return Result.Failure<SchedulingResponseDto>(
                previousRequest.FailureCode ?? SchedulingErrorCodes.ConstraintsInfeasible,
                previousRequest.FailureMessage ?? "The selected constraints cannot produce an itinerary.");
        }

        var itinerary = await dbContext.Itineraries
            .AsNoTracking()
            .Include(item => item.Items)
            .ThenInclude(item => item.PointOfInterest)
            .ThenInclude(poi => poi!.Category)
            .SingleAsync(item => item.SchedulingRequestId == previousRequest.Id, cancellationToken);
        return Result.Success(ToResponse(previousRequest, itinerary));
    }

    private static Result<SchedulingResponseDto> Infeasible(string message) =>
        Result.Failure<SchedulingResponseDto>(SchedulingErrorCodes.ConstraintsInfeasible, message);

    private static IReadOnlyList<PointOfInterest> SelectMatrixCandidates(
        IReadOnlyCollection<PointOfInterest> selectablePois,
        IReadOnlyCollection<long> mandatoryPoiIds,
        IReadOnlyDictionary<long, PoiRankingSnapshotEntry> optionalRankingEntries,
        CandidatePoolFunnelDiagnostics funnel,
        string transportMode,
        int maxMatrixCandidates)
    {
        var mandatoryIds = mandatoryPoiIds.ToHashSet();
        PointOfInterest[] mandatoryPois = selectablePois
            .Where(poi => mandatoryIds.Contains(poi.Id))
            .ToArray();
        PoiRankingSnapshotEntry[] optionalCandidates = selectablePois
            .Where(poi => !mandatoryIds.Contains(poi.Id))
            .Select(poi => optionalRankingEntries[poi.Id])
            .ToArray();
        MatrixCandidateSelection selection = MatrixCandidateSelector.Select(
            mandatoryPois.Select(poi => poi.Id).ToArray(),
            optionalCandidates,
            maxMatrixCandidates);
        funnel.SetMatrixSelection(
            selection.OptionalCapacity,
            selection.SelectedOptionalCount,
            selection.OrderedPoiIds.Count + 2,
            transportMode);
        Dictionary<long, PointOfInterest> poisById = selectablePois.ToDictionary(poi => poi.Id);

        return selection.OrderedPoiIds.Select(id => poisById[id]).ToArray();
    }

    /// <summary>
    /// The input of a run: where the trip starts and ends, its window, how it travels, rests and spends. The preview
    /// builds the same input from the chosen places alone, so what it says is what creation does.
    /// </summary>
    internal static GenerationInput BuildInput(
        CanonicalSchedulingRequest canonical,
        TimeZoneInfo timeZone,
        PointOfInterest? endPoi,
        IReadOnlyCollection<GenerationCandidate> candidates,
        IReadOnlySet<string>? lovedCategories) =>
        new(
            canonical.StartAtUtc,
            timeZone,
            new RoutePoint(canonical.StartLatitude, canonical.StartLongitude),
            endPoi is null
                ? new RoutePoint(canonical.StartLatitude, canonical.StartLongitude)
                : new RoutePoint(endPoi.Latitude, endPoi.Longitude, endPoi.Id),
            canonical.AvailableMinutes,
            canonical.TransportMode,
            canonical.RestPreference,
            canonical.BudgetVnd,
            candidates,
            canonical.MandatoryPoiIds,
            lovedCategories,
            canonical.LunchBreak);

    internal static GenerationCandidate ToCandidate(
        PointOfInterest poi,
        IReadOnlySet<string> preferenceTokens,
        PoiRankingSnapshotEntry? rankingEntry) =>
        new(
            poi.Id,
            poi.Name,
            new RoutePoint(poi.Latitude, poi.Longitude, poi.Id > 0 ? poi.Id : null),
            poi.AverageVisitDurationMinutes,
            poi.EstimatedVisitCost,
            poi.OpeningHours
                .Where(hours => !hours.IsClosed && hours.OpenTime.HasValue && hours.CloseTime.HasValue)
                .Select(hours => new GenerationOpeningHours(
                    hours.DayOfWeek,
                    hours.OpenTime!.Value,
                    hours.CloseTime!.Value))
                .ToArray(),
            TripMateBaseScore: rankingEntry?.TripMateBaseScore,
            EffectiveDesirabilityScore: rankingEntry?.EffectiveDesirabilityScore,
            ScenicScoreForRanking: rankingEntry?.ScenicScoreForRanking,
            PhotoRatingForRanking: rankingEntry?.PhotoRatingForRanking,
            EstimatedVisitCostForRanking: rankingEntry?.EstimatedVisitCostForRanking,
            PreferenceScore: TravelerPreferenceScoring.CalculatePreferenceScore(poi, preferenceTokens),
            ScenicScore: poi.ScenicScore,
            PhotoRating: poi.PhotoRating,
            CategoryName: poi.Category.Name,
            HasShelter: poi.HasShelter,
            IndoorOutdoor: poi.IndoorOutdoor,
            Tags: poi.PoiTags.Select(mapping => mapping.Tag.Name).ToArray());

    private static PoiRankingSnapshotEntry GetRequiredRankingEntry(
        PoiRankingSnapshot snapshot,
        long poiId) =>
        snapshot.Entries.TryGetValue(poiId, out PoiRankingSnapshotEntry? entry)
            ? entry
            : throw new InvalidOperationException(
                $"The ranking snapshot is missing the pooled POI {poiId}.");

    private static SchedulingResponseDto ToResponse(
        SchedulingRequest schedulingRequest,
        Itinerary itinerary,
        GeneratedItineraryPlan plan,
        IReadOnlyDictionary<long, ExplanationPoiMetadata> poiMetadata,
        IReadOnlyDictionary<int, string>? explanations = null) =>
        new(
            schedulingRequest.Id,
            itinerary.Id,
            itinerary.Title ?? string.Empty,
            itinerary.Status,
            plan.TotalEstimatedCost,
            plan.TotalDurationMinutes,
            plan.Items.Select(item => new SchedulingItemDto(
                item.SequenceNo,
                item.PointOfInterestId,
                item.PointOfInterestName,
                item.Kind,
                item.PlannedArrivalUtc,
                item.PlannedDepartureUtc,
                (int)(item.PlannedDepartureUtc - item.PlannedArrivalUtc).TotalMinutes,
                item.TravelDurationToNextMinutes,
                item.EstimatedCost,
                item.IsMandatory,
                // The same wording as the saved itinerary (GeneratedItineraryItemMapper).
                StopReasons.ForTraveler(item.Kind, item.RecommendationReason),
                explanations is not null
                    ? explanations[item.SequenceNo]
                    : null,
                CostKindPolicy.FromCategory(
                    item.PointOfInterestId is { } poiId && poiMetadata.TryGetValue(poiId, out var metadata)
                        ? metadata.CategoryName
                        : null),
                item.TravelDistanceToNextMeters,
                item.TransportModeToNext)).ToArray(),
            SchedulingProvenanceDto.From(plan.Provenance),
            ItineraryBoundaryLegDto.FromGenerated(plan.InitialLeg),
            ItineraryBoundaryLegDto.FromGenerated(plan.ReturnLeg));

    private static SchedulingResponseDto ToResponse(SchedulingRequest schedulingRequest, Itinerary itinerary)
    {
        var items = itinerary.Items.OrderBy(item => item.SequenceNo).ToArray();
        return new SchedulingResponseDto(
            schedulingRequest.Id,
            itinerary.Id,
            itinerary.Title ?? string.Empty,
            itinerary.Status,
            items.Sum(item => item.EstimatedCost ?? 0m),
            itinerary.ValidFromUtc.HasValue && itinerary.ValidToUtc.HasValue
                ? (int)Math.Ceiling((itinerary.ValidToUtc.Value - itinerary.ValidFromUtc.Value).TotalMinutes)
                : 0,
            items.Select(item => new SchedulingItemDto(
                item.SequenceNo,
                item.PointOfInterestId,
                item.PointOfInterest?.Name,
                item.Kind,
                // Items were created via ItineraryItem.Create in this flow, so both values exist.
                item.PlannedArrivalUtc!.Value,
                item.PlannedDepartureUtc!.Value,
                item.StayDurationMinutes,
                item.TravelDurationToNextMinutes,
                item.EstimatedCost,
                item.IsMandatory,
                StopReasons.ForTraveler(item.Kind, item.RecommendationReason),
                item.FriendlyExplanation,
                CostKindPolicy.FromCategory(item.PointOfInterest?.Category?.Name),
                item.TravelDistanceToNextMeters,
                item.TransportModeToNext)).ToArray(),
            SchedulingProvenanceDto.From(itinerary),
            ItineraryBoundaryLegDto.From(itinerary.InitialBoundaryLeg, schedulingRequest.TransportMode),
            ItineraryBoundaryLegDto.From(itinerary.ReturnBoundaryLeg, schedulingRequest.TransportMode));
    }

    internal static string ComputeRequestHash(CreateSchedulingRequestCommand command) =>
        ComputeRequestHash(CanonicalSchedulingRequest.From(command));

    private static string ComputeRequestHash(CanonicalSchedulingRequest command)
    {
        var payload = string.Join('|',
            command.StartAtUtc.ToString("O", CultureInfo.InvariantCulture),
            command.TimeZoneId,
            command.StartLatitude.ToString("G29", CultureInfo.InvariantCulture),
            command.StartLongitude.ToString("G29", CultureInfo.InvariantCulture),
            command.ExplorationLatitude.ToString("G29", CultureInfo.InvariantCulture),
            command.ExplorationLongitude.ToString("G29", CultureInfo.InvariantCulture),
            command.EndPoiId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            command.ReturnToStart,
            command.AvailableMinutes.ToString(CultureInfo.InvariantCulture),
            command.TransportMode,
            command.SearchRadiusKm.ToString("G29", CultureInfo.InvariantCulture),
            command.BudgetVnd?.ToString("G29", CultureInfo.InvariantCulture) ?? string.Empty,
            string.Join(',', command.MandatoryPoiIds.Order()),
            command.RestPreference);
        if (command.StartLocationName is not null)
        {
            payload = $"{payload}|startName={command.StartLocationName}";
        }
        // Appended only when on, so a client that never sends them keeps the hash it had before.
        if (command.AllowShorterVisits)
        {
            payload = $"{payload}|shorterVisits";
        }
        if (command.LunchBreak)
        {
            payload = $"{payload}|lunchBreak";
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    internal sealed record CanonicalSchedulingRequest(
        long TravelerUserId,
        Guid IdempotencyKey,
        DateTimeOffset StartAtUtc,
        string TimeZoneId,
        decimal StartLatitude,
        decimal StartLongitude,
        decimal ExplorationLatitude,
        decimal ExplorationLongitude,
        long? EndPoiId,
        bool ReturnToStart,
        int AvailableMinutes,
        TransportMode TransportMode,
        decimal SearchRadiusKm,
        decimal? BudgetVnd,
        IReadOnlyList<long> MandatoryPoiIds,
        RestPreference RestPreference,
        string? StartLocationName,
        bool AllowShorterVisits,
        bool LunchBreak)
    {
        public static CanonicalSchedulingRequest From(CreateSchedulingRequestCommand command) =>
            new(
                command.TravelerUserId,
                command.IdempotencyKey,
                command.StartAt.ToUniversalTime(),
                command.TimeZoneId.Trim(),
                NormalizeCoordinate(command.StartLatitude),
                NormalizeCoordinate(command.StartLongitude),
                NormalizeCoordinate(command.ExplorationLatitude),
                NormalizeCoordinate(command.ExplorationLongitude),
                command.EndPoiId,
                command.ReturnToStart,
                command.AvailableMinutes,
                command.TransportMode,
                NormalizeDecimal(command.SearchRadiusKm, 2),
                command.BudgetVnd is decimal budget ? NormalizeDecimal(budget, 2) : null,
                (command.MandatoryPoiIds ?? []).Order().ToArray(),
                command.RestPreference,
                NormalizeOptionalName(command.StartLocationName),
                command.AllowShorterVisits,
                command.LunchBreak);

        private static string? NormalizeOptionalName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            return value.Trim();
        }

        private static decimal NormalizeCoordinate(decimal value) =>
            NormalizeDecimal(value, 6);

        private static decimal NormalizeDecimal(decimal value, int decimals) =>
            Math.Round(value, decimals, MidpointRounding.AwayFromZero);
    }
    private sealed record FreshGenerationContext(
        SchedulingRequest SchedulingRequest,
        Itinerary Itinerary,
        GeneratedItineraryPlan Plan,
        IReadOnlyCollection<string> PreferenceTokens,
        IReadOnlyDictionary<long, ExplanationPoiMetadata> PoiMetadata);

    private enum ReservationDecisionKind
    {
        Owned,
        Wait,
        Replay,
        Failed,
    }

    private sealed record ReservationDecision(
        ReservationDecisionKind Kind,
        long RequestId,
        int GenerationAttempt,
        bool CreatedNew,
        Result<SchedulingResponseDto>? Failure)
    {
        public static ReservationDecision Owned(
            long requestId,
            int generationAttempt,
            bool createdNew) =>
            new(ReservationDecisionKind.Owned, requestId, generationAttempt, createdNew, null);

        public static ReservationDecision Waiting(long requestId) =>
            new(ReservationDecisionKind.Wait, requestId, 0, false, null);

        public static ReservationDecision Replay(long requestId) =>
            new(ReservationDecisionKind.Replay, requestId, 0, false, null);

        public static ReservationDecision Failed(Result<SchedulingResponseDto> failure) =>
            new(ReservationDecisionKind.Failed, 0, 0, false, failure);
    }

    private sealed record ReservationObservation(
        long RequestId,
        string RequestHash,
        SchedulingRequestStatus Status,
        DateTimeOffset? GenerationLeaseExpiresAtUtc);

    private sealed record PreparedGeneration(
        string SnapshotHash,
        IReadOnlyCollection<string> PreferenceTokens,
        IReadOnlyDictionary<long, ExplanationPoiMetadata> ExplanationMetadata,
        GeneratedItineraryPlan? Plan,
        string? FailureMessage,
        PoiRankingSnapshot? RankingSnapshot,
        string? FailureCode = null)
    {
        public bool BehaviorWasUsed => RankingSnapshot is not null;

        public static PreparedGeneration Infeasible(
            string snapshotHash,
            IReadOnlyCollection<string> preferenceTokens,
            IReadOnlyDictionary<long, ExplanationPoiMetadata> explanationMetadata,
            string failureMessage,
            PoiRankingSnapshot? rankingSnapshot = null,
            string failureCode = SchedulingErrorCodes.ConstraintsInfeasible) =>
            new(
                snapshotHash,
                preferenceTokens.ToArray(),
                explanationMetadata,
                null,
                failureMessage,
                rankingSnapshot,
                failureCode);

        public static PreparedGeneration Successful(
            string snapshotHash,
            IReadOnlyCollection<string> preferenceTokens,
            IReadOnlyDictionary<long, ExplanationPoiMetadata> explanationMetadata,
            GeneratedItineraryPlan plan,
            PoiRankingSnapshot rankingSnapshot) =>
            new(
                snapshotHash,
                preferenceTokens.ToArray(),
                explanationMetadata,
                plan,
                null,
                rankingSnapshot);
    }

    private sealed class FunnelMeasuringRouteDurationProvider(
        IRouteDurationProvider inner,
        CandidatePoolFunnelDiagnostics funnel) : IRouteDurationProvider
    {
        public bool SupportsTransportMode(TransportMode transportMode) => inner.SupportsTransportMode(transportMode);

        public async Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            long startedAt = Stopwatch.GetTimestamp();
            try
            {
                return await inner.GetMatrixAsync(points, transportMode, cancellationToken);
            }
            finally
            {
                funnel.RecordStageDuration(
                    CandidatePoolFunnelDimensions.StageMatrix,
                    Stopwatch.GetElapsedTime(startedAt));
            }
        }
    }

    private static bool ShouldSampleShadow(long requestId, double sampleRate)
    {
        if (sampleRate >= 1.0)
        {
            return true;
        }

        if (sampleRate <= 0.0)
        {
            return false;
        }

        return new Random(unchecked((int)requestId)).NextDouble() < sampleRate;
    }

    private enum FinalizeDecisionKind
    {
        Completed,
        RetrySnapshot,
        LostOwnership,
    }

    private sealed record FinalizeDecision(
        FinalizeDecisionKind Kind,
        Result<SchedulingResponseDto>? Result,
        string Outcome,
        FreshGenerationContext? FreshGeneration)
    {
        public static FinalizeDecision Completed(
            Result<SchedulingResponseDto> result,
            string outcome,
            FreshGenerationContext? freshGeneration = null) =>
            new(FinalizeDecisionKind.Completed, result, outcome, freshGeneration);

        public static FinalizeDecision RetrySnapshot(string outcome) =>
            new(FinalizeDecisionKind.RetrySnapshot, null, outcome, null);

        public static FinalizeDecision LostOwnership(string outcome) =>
            new(FinalizeDecisionKind.LostOwnership, null, outcome, null);
    }

    /// <summary>Kept for callers of the scaling; it lives in <see cref="EffectiveSchedulingSettings"/>.</summary>
    internal static RouteDurationMatrix ScaleDurations(RouteDurationMatrix matrix, double factor) =>
        EffectiveSchedulingSettings.ScaleDurations(matrix, factor);
}