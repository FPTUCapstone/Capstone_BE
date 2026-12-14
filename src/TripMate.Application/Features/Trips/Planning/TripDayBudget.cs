namespace TripMate.Application.Features.Trips.Planning;

/// <summary>The share of the trip budget one day may spend.</summary>
internal static class TripDayBudget
{
    /// <summary>A day budget must be positive; an exactly consumed trip budget still leaves this much.</summary>
    private const decimal Minimum = 0.01m;

    /// <param name="chosenCostFromThisDayOn">Cost of the chosen places of this day and of every later day.</param>
    public static decimal? For(decimal? tripBudget, decimal spent, IReadOnlyList<decimal> chosenCostFromThisDayOn)
    {
        if (tripBudget is not { } budget)
        {
            return null;
        }

        var free = Math.Max(0m, budget - spent - chosenCostFromThisDayOn.Sum());
        var share = chosenCostFromThisDayOn[0] + (free / chosenCostFromThisDayOn.Count);
        return Math.Max(Minimum, Math.Floor(share * 100m) / 100m);
    }
}