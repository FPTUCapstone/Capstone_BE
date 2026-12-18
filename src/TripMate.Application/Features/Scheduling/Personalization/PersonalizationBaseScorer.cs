namespace TripMate.Application.Features.Scheduling.Personalization;

internal sealed class PersonalizationBaseScorer
{
    private readonly PersonalizationRankingOptions _options;

    internal PersonalizationBaseScorer(PersonalizationRankingOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// Convex blend <c>(1 - w) × weighted five components + w × Notable</c> with w = <c>NotableWeight</c>: the five
    /// weights still sum to 1, so the score stays within [0, 1] (the invariant of the solver input). w = 0 is the
    /// plain weighted sum.
    /// </summary>
    internal decimal Score(
        PersonalizationPoiFeatures features,
        decimal personalBehaviorAffinity)
    {
        decimal components =
            (_options.CategoryAffinityWeight * features.CategoryAffinity)
            + (_options.TagAffinityWeight * features.TagAffinity)
            + (_options.BehaviorAffinityWeight * personalBehaviorAffinity)
            + (_options.ScenicQualityWeight * features.ScenicQuality)
            + (_options.PhotoQualityWeight * features.PhotoQuality);

        return ((1m - _options.NotableWeight) * components)
            + (_options.NotableWeight * features.Notable);
    }
}