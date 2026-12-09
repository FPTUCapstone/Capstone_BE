using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// Visits the chosen places faster, within <see cref="ElasticVisitCompression"/>, when they do not fit otherwise.
/// Call it only for a traveler who allowed shorter visits.
/// </summary>
public static class ShorterVisitFitter
{
    /// <summary>
    /// <paramref name="input"/> with its mandatory places shortened. Suggested places keep their duration, and the
    /// input itself is returned when shortening is not needed or not enough.
    /// </summary>
    public static async Task<GenerationInput> ShortenChosenAsync(
        GenerationInput input,
        IRouteDurationProvider routing,
        SchedulingGenerationOptions options,
        CancellationToken cancellationToken)
    {
        if (input.MandatoryPoiIds.Count == 0)
        {
            return input;
        }

        var chosenOnly = input with
        {
            Candidates = input.Candidates.Where(candidate => input.MandatoryPoiIds.Contains(candidate.Id)).ToArray(),
        };
        var fitted = await TryFitAsync(chosenOnly, routing, options, cancellationToken);
        if (fitted is null || ReferenceEquals(fitted, chosenOnly))
        {
            return input;
        }

        var shortened = fitted.Candidates.ToDictionary(candidate => candidate.Id);
        return input with
        {
            Candidates = input.Candidates
                .Select(candidate => shortened.GetValueOrDefault(candidate.Id, candidate))
                .ToArray(),
        };
    }

    /// <summary>
    /// <paramref name="chosenOnly"/> (mandatory places only) itself when it already fits, a shortened copy when
    /// shortening makes it fit, and null otherwise.
    /// </summary>
    public static async Task<GenerationInput?> TryFitAsync(
        GenerationInput chosenOnly,
        IRouteDurationProvider routing,
        SchedulingGenerationOptions options,
        CancellationToken cancellationToken)
    {
        // The weighted CSP needs scores to run. Every chosen place is in any plan, so neutral ones are enough.
        var weighted = options.Csp.Mode == ObjectiveMode.WeightedUtility
            ? new WeightedRequestInputsFactory().Create(chosenOnly.Candidates, profile: null, chosenOnly)
            : null;
        var generation = new ItineraryGenerationService(routing, options);
        var plan = await generation.GenerateAsync(chosenOnly, weighted, cancellationToken);
        if (plan.IsSuccess)
        {
            return chosenOnly;
        }

        // A timeout does not show that the places do not fit, so nothing is shortened because of it.
        if (plan.ErrorCode == SchedulingErrorCodes.GenerationTimedOut)
        {
            return null;
        }

        var chosenIds = chosenOnly.Candidates.Select(candidate => candidate.Id).ToArray();
        var fullyShortened = ElasticVisitCompression.ApplyCompression(chosenOnly, chosenIds);
        if (ReferenceEquals(fullyShortened, chosenOnly))
        {
            return null;
        }

        // Measure the overflow in a window long enough for everything. A short window never gets an automatic rest,
        // so the long one must not count it.
        var relaxed = chosenOnly with
        {
            AvailableMinutes = SchedulingRequest.MaxAvailableMinutes,
            RestPreference = ItineraryScheduleEvaluator.NeedsRest(chosenOnly, int.MaxValue, restCount: 0)
                ? chosenOnly.RestPreference
                : RestPreference.None,
        };
        var relaxedPlan = await generation.GenerateAsync(relaxed, weighted, cancellationToken);
        var deadline = chosenOnly.StartAtUtc.AddMinutes(chosenOnly.AvailableMinutes);
        if (relaxedPlan.IsSuccess && relaxedPlan.Value.EndAtUtc > deadline)
        {
            var overflowMinutes = (int)Math.Ceiling((relaxedPlan.Value.EndAtUtc - deadline).TotalMinutes);
            var proportional = ElasticVisitCompression.ApplyCompression(chosenOnly, chosenIds, overflowMinutes);
            if ((await generation.GenerateAsync(proportional, weighted, cancellationToken)).IsSuccess)
            {
                return proportional;
            }
        }

        return (await generation.GenerateAsync(fullyShortened, weighted, cancellationToken)).IsSuccess
            ? fullyShortened
            : null;
    }
}