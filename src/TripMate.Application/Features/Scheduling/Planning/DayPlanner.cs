using TripMate.Application.Common.Models;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Scheduling.Planning;

/// <summary>
/// Plans one day, the same way for a single-day itinerary and for every day of a trip: shorter visits when allowed,
/// the solver, an over-time draft when only time is missing, and the time-of-day pass.
/// </summary>
internal static class DayPlanner
{
    internal sealed record Outcome(Result<GeneratedItineraryPlan> Plan, GenerationInput Input, bool IsOvertimeDraft);

    /// <param name="traitPois">The places of <paramref name="input"/>, read by the time-of-day pass.</param>
    /// <param name="fillOvertime">Fills the spare time an over-time draft that left places out may have.</param>
    public static async Task<Outcome> PlanAsync(
        GenerationInput input,
        bool allowShorterVisits,
        WeightedRequestInputs? weighted,
        IRouteDurationProvider routing,
        SchedulingGenerationOptions options,
        TimeOfDayOptions timeOfDayOptions,
        IReadOnlyCollection<PointOfInterest> traitPois,
        Func<GenerationInput, OvertimeDraft.Outcome, CancellationToken, Task<GeneratedItineraryPlan>> fillOvertime,
        CancellationToken cancellationToken)
    {
        if (allowShorterVisits)
        {
            input = await ShorterVisitFitter.ShortenChosenAsync(input, routing, options, cancellationToken);
        }

        var plan = await new ItineraryGenerationService(routing, options)
            .GenerateAsync(input, weighted, cancellationToken);

        // UC-10 draft overflow (5.1): chosen places that need more time than the window still give a draft
        // that the traveler adjusts, up to midnight, instead of an error.
        if (plan.IsFailure && plan.ErrorCode != SchedulingErrorCodes.GenerationTimedOut)
        {
            var overtime = await OvertimeDraft.TryPlanAsync(input, routing, options, cancellationToken);
            if (overtime is not null)
            {
                // An over-time draft keeps the order it was planned in: the time-of-day pass works inside the window.
                return new Outcome(
                    Result.Success(await fillOvertime(input, overtime, cancellationToken)),
                    input,
                    IsOvertimeDraft: true);
            }
        }

        if (plan.IsSuccess)
        {
            // REVIEW2 D10 option A: reorder for the time of day when the trip stays at most a few minutes longer.
            plan = Result.Success(await new TimeOfDayRefiner(routing, options, timeOfDayOptions)
                .RefineAsync(input, plan.Value, TimeOfDayTraitsFactory.From(traitPois), cancellationToken));
        }

        return new Outcome(plan, input, IsOvertimeDraft: false);
    }
}