using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Preview;

/// <summary>
/// Builds the input of the chosen places the way <see cref="CreateSchedulingRequestCommandHandler"/> does and asks
/// <see cref="PlanFeasibilityAnalyzer"/>. It only reads: no request or itinerary is saved, and nothing is ranked or
/// explained by the AI. The places the system would suggest are not loaded, so only the chosen places and the end
/// place are read.
/// </summary>
public sealed class PreviewSchedulingRequestQueryHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider dateTimeProvider,
    IRouteDurationProvider routeDurationProvider,
    SchedulingGenerationOptions? generationOptions = null,
    WeightedRequestInputsFactory? weightedInputsFactory = null,
    ILogger<PreviewSchedulingRequestQueryHandler>? logger = null)
    : IRequestHandler<PreviewSchedulingRequestQuery, Result<PlanFeasibility>>
{
    private readonly SchedulingGenerationOptions _options = generationOptions ?? new SchedulingGenerationOptions();

    public async Task<Result<PlanFeasibility>> Handle(
        PreviewSchedulingRequestQuery query,
        CancellationToken cancellationToken)
    {
        var canonical = CreateSchedulingRequestCommandHandler.CanonicalSchedulingRequest.From(query.Request);
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(canonical.TimeZoneId);
        var placeIds = canonical.MandatoryPoiIds.Concat(canonical.EndPoiId.HasValue ? [canonical.EndPoiId.Value] : []).ToArray();
        var places = placeIds.Length == 0
            ? []
            : await dbContext.PointsOfInterest
                .WithPlanningIncludes()
                .Where(poi => placeIds.Contains(poi.Id))
                .ToDictionaryAsync(poi => poi.Id, cancellationToken);

        // The refusals of creation, checked in this order: the end place, then public transit, then the chosen places.
        // Creation looks at the chosen places before public transit, so a request that breaks both gets the transit
        // refusal here and the place refusal there.
        PointOfInterest? endPoi = null;
        if (canonical.EndPoiId.HasValue
            && (!places.TryGetValue(canonical.EndPoiId.Value, out endPoi) || endPoi.Status != PointOfInterestStatus.Active))
        {
            return Failure(CreateSchedulingRequestCommandHandler.UnavailableEndPoiMessage);
        }

        if (canonical.TransportMode == TransportMode.PublicTransit
            && !routeDurationProvider.SupportsTransportMode(canonical.TransportMode))
        {
            return Failure(CreateSchedulingRequestCommandHandler.UnsupportedPublicTransitMessage);
        }

        if (canonical.MandatoryPoiIds.Count == 0)
        {
            return Result.Success(new PlanFeasibility(true, null, [], []));
        }

        var accommodationPoiIds = await PlanningPoiEligibility.AccommodationPoiIdsAsync(dbContext, cancellationToken);
        var unavailable = new List<BlockedPlace>();
        var chosenIds = new List<long>();
        foreach (var id in canonical.MandatoryPoiIds)
        {
            var poi = places.GetValueOrDefault(id);
            if (PlanningPoiEligibility.ChosenPlaceBlockReason(poi, accommodationPoiIds, id) is { } reason)
            {
                // The name of a place that is not public (inactive, pending, rejected) is not given out.
                unavailable.Add(new BlockedPlace(
                    id,
                    poi is { Status: PointOfInterestStatus.Active } ? poi.Name : string.Empty,
                    reason,
                    null));
            }
            else
            {
                chosenIds.Add(id);
            }
        }

        if (chosenIds.Count == 0)
        {
            return Result.Success(new PlanFeasibility(false, null, [], unavailable));
        }

        var travelerProfile = await dbContext.TravelerProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.UserId == canonical.TravelerUserId, cancellationToken);
        var preferenceTokens = TravelerPreferenceScoring.ParsePreferenceTokens(travelerProfile?.InterestTagsJson);
        var lovedCategories = (weightedInputsFactory ?? new WeightedRequestInputsFactory(new PersonalParamsFactory()))
            .DeriveLovedCategories(travelerProfile);
        var chosenOnly = CreateSchedulingRequestCommandHandler.BuildInput(
            canonical,
            timeZone,
            endPoi,
            chosenIds
                .Select(id => CreateSchedulingRequestCommandHandler.ToCandidate(places[id], preferenceTokens, null))
                .ToArray(),
            lovedCategories) with
        {
            MandatoryPoiIds = chosenIds,
        };
        var primaryPoiId = CreateSchedulingRequestCommandHandler.ResolvePrimaryPoiId(
            chosenOnly.Candidates,
            chosenIds,
            canonical.ExplorationLatitude,
            canonical.ExplorationLongitude);

        // The options and the (speed-adjusted) roads of creation, so every offer is judged as creation will run it.
        var effective = await EffectiveSchedulingSettings.ResolveAsync(
            dbContext,
            _options,
            routeDurationProvider,
            canonical.TransportMode,
            cancellationToken);

        // One matrix serves the shortening and every trial run.
        var routing = new MemoizingRouteDurationProvider(effective.RouteDurationProvider);
        try
        {
            return Result.Success(await AnalyzeAsync(
                chosenOnly,
                primaryPoiId,
                query.Request.AllowShorterVisits,
                unavailable,
                routing,
                effective.Options,
                cancellationToken));
        }
        catch (RouteDurationProviderException ex) when (
            canonical.TransportMode == TransportMode.PublicTransit
            && ex.FailureKind == RouteDurationProviderFailureKind.UnsupportedMode)
        {
            return Failure(CreateSchedulingRequestCommandHandler.UnsupportedPublicTransitMessage);
        }
        catch (RouteDurationProviderException ex)
        {
            logger?.LogWarning(
                ex,
                "Route duration provider failure provider={Provider}; operation={Operation}; category={Category}.",
                ex.ProviderName,
                "duration-matrix",
                ex.FailureKind);
            cancellationToken.ThrowIfCancellationRequested();
            return Result.Failure<PlanFeasibility>(
                SchedulingErrorCodes.RoutingProviderUnavailable,
                CreateSchedulingRequestCommandHandler.RoutingUnavailableMessage);
        }
    }

    private async Task<PlanFeasibility> AnalyzeAsync(
        GenerationInput chosenOnly,
        long? primaryPoiId,
        bool allowShorterVisits,
        IReadOnlyList<BlockedPlace> unavailable,
        IRouteDurationProvider routing,
        SchedulingGenerationOptions options,
        CancellationToken cancellationToken)
    {
        // R1: a traveler who allows shorter visits is offered them first, silently: if they make the places fit,
        // creation does the same and there is nothing to offer.
        var fitted = allowShorterVisits
            ? await ShorterVisitFitter.TryFitAsync(chosenOnly, routing, options, cancellationToken)
            : null;
        var analysis = fitted is not null
            ? new PlanFeasibility(true, null, [], [])
            : await new PlanFeasibilityAnalyzer(routing, options, dateTimeProvider.UtcNow)
                .AnalyzeAsync(chosenOnly, cancellationToken, primaryPoiId);
        if (allowShorterVisits && !analysis.Feasible)
        {
            // Creation shortens the same way, and the offered values fit without it.
            analysis = analysis with { Options = analysis.Options.Select(option => option with { AllowShorterVisits = true }).ToArray() };
        }

        if (unavailable.Count == 0)
        {
            return analysis;
        }

        // The unavailable places leave every offer; what remains is judged on its own.
        var unavailableIds = unavailable.Select(place => place.PoiId).ToArray();
        if (!analysis.Feasible)
        {
            return new PlanFeasibility(
                false,
                null,
                analysis.Options
                    .Select(option => option with { DroppedPoiIds = [.. unavailableIds, .. option.DroppedPoiIds] })
                    .ToArray(),
                [.. unavailable, .. analysis.BlockedPlaces]);
        }

        var asCreated = fitted ?? chosenOnly;
        var plan = await ItineraryGenerationService.ForTrialRuns(routing, options).GenerateAsync(asCreated, cancellationToken);
        var drop = plan.IsFailure
            ? []
            : new[]
            {
                new PlanOption(
                    PlanOptionKind.DropPlaces,
                    asCreated.StartAtUtc,
                    asCreated.AvailableMinutes,
                    asCreated.MandatoryPoiIds.ToArray(),
                    allowShorterVisits,
                    asCreated.BudgetVnd,
                    plan.Value.EndAtUtc,
                    ShortenedVisits(chosenOnly, asCreated),
                    unavailableIds),
            };
        return new PlanFeasibility(false, null, drop, unavailable);
    }

    private static ShortenedVisit[] ShortenedVisits(GenerationInput before, GenerationInput after) =>
        before.Candidates
            .Join(
                after.Candidates,
                candidate => candidate.Id,
                shortened => shortened.Id,
                (candidate, shortened) => new ShortenedVisit(
                    candidate.Id,
                    candidate.VisitDurationMinutes,
                    shortened.VisitDurationMinutes))
            .Where(visit => visit.ToMinutes < visit.FromMinutes)
            .ToArray();

    private static Result<PlanFeasibility> Failure(string message) =>
        Result.Failure<PlanFeasibility>(SchedulingErrorCodes.ConstraintsInfeasible, message);
}