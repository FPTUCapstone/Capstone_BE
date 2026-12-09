using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Personalization;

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
    /// <paramref name="chosenOnly"/> (mandatory places only) itself when it already fits, the copy with the smallest
    /// cut that a run found to fit when shortening helps, and null otherwise.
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
        if (ReferenceEquals(fullyShortened, chosenOnly)
            || !(await generation.GenerateAsync(fullyShortened, weighted, cancellationToken)).IsSuccess)
        {
            return null;
        }

        // Search for the smallest cut that fits. The overflow cannot be measured with a longer window: a visit that
        // misses a closing time moves to another day, so the wait would count as missing time.
        var smallestFitting = fullyShortened;
        var tooFew = 0;
        var enough = chosenOnly.Candidates.Sum(ElasticVisitCompression.MaxReductionMinutes);
        while (enough - tooFew > 1)
        {
            var minutes = tooFew + ((enough - tooFew) / 2);
            var shortened = ElasticVisitCompression.ApplyCompression(chosenOnly, chosenIds, minutes);
            if ((await generation.GenerateAsync(shortened, weighted, cancellationToken)).IsSuccess)
            {
                smallestFitting = shortened;
                enough = minutes;
            }
            else
            {
                tooFew = minutes;
            }
        }

        return smallestFitting;
    }
}