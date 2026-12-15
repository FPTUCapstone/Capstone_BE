using TripMate.Application.Features.Scheduling.Common;

namespace TripMate.Application.Features.Scheduling.Personalization;

/// <summary>
/// Pure rule that scales the catalog visit duration by the traveler's pace.
/// Precedence at the call sites: minutes typed by the traveler (<c>IsStayCustom</c>, applied afterwards by the
/// caller) > mandatory places (kept at the catalog duration) > every other candidate (scaled).
/// Lives in <c>Scheduling/Personalization</c>, so it is not part of the solver-comparison hash.
/// </summary>
internal static class VisitDurationPolicy
{
    public const double MinFactor = 0.5;
    public const double MaxFactor = 1.5;

    private const int StepMinutes = 5;
    private const int MinMinutes = 15;
    private const int MaxMinutes = 600;

    /// <summary><c>clamp(round5(original × factor, AwayFromZero), 15, 600)</c>.</summary>
    public static int Scale(int originalMinutes, double factor)
    {
        var scaled = (int)(Math.Round(originalMinutes * factor / StepMinutes, MidpointRounding.AwayFromZero) * StepMinutes);
        return Math.Clamp(scaled, MinMinutes, MaxMinutes);
    }

    /// <summary>
    /// Returns <paramref name="candidates"/> itself when <paramref name="factor"/> is 1.0 (nothing changes, not even odd
    /// minutes such as 62); otherwise a copy where only the non-mandatory candidates are scaled.
    /// </summary>
    public static IReadOnlyList<GenerationCandidate> Apply(
        IReadOnlyList<GenerationCandidate> candidates,
        IReadOnlyCollection<long> mandatoryPoiIds,
        double factor)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(mandatoryPoiIds);

        if (factor == 1.0)
        {
            return candidates;
        }

        var mandatory = mandatoryPoiIds as ISet<long> ?? mandatoryPoiIds.ToHashSet();
        return candidates
            .Select(candidate => mandatory.Contains(candidate.Id)
                ? candidate
                : candidate with { VisitDurationMinutes = Scale(candidate.VisitDurationMinutes, factor) })
            .ToArray();
    }
}