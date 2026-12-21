using System.Globalization;

namespace TripMate.Application.Features.Tours.SemanticSearch;

public sealed record TourHybridCandidateMeta(
    long TourId,
    string Title,
    decimal? RawAverage);

public sealed record TourHybridFusionResult(
    IReadOnlyList<long> RankedTourIds,
    IReadOnlyDictionary<long, double> Scores);

/// <summary>
/// Pure hybrid relevance gating and weighted Reciprocal Rank Fusion (RRF) engine.
/// Ensures out-of-domain queries return empty results, non-relevance sorts stay scoped to
/// truly relevant tours, and exact/lexical hits retain priority over weak semantic neighbors.
/// </summary>
public static class TourHybridRanking
{
    private static readonly CompareInfo VietnameseInvariantCompare = CultureInfo.InvariantCulture.CompareInfo;

    public static IReadOnlyList<TourSemanticMatch> GateSemanticMatches(
        IReadOnlyList<TourSemanticMatch> sqlEligibleMatches,
        bool hasLexicalMatches,
        TourHybridScoringConfig scoring)
    {
        ArgumentNullException.ThrowIfNull(sqlEligibleMatches);
        ArgumentNullException.ThrowIfNull(scoring);

        TourSemanticMatch[] ordered = sqlEligibleMatches
            .Where(match => match.TourId > 0 && double.IsFinite(match.Score) && match.Score >= scoring.MinCosineScore)
            .GroupBy(match => match.TourId)
            .Select(group => new TourSemanticMatch(group.Key, group.Max(item => item.Score)))
            .OrderByDescending(match => match.Score)
            .ThenBy(match => match.TourId)
            .ToArray();

        if (ordered.Length == 0)
        {
            return [];
        }

        double topScore = ordered[0].Score;

        // Out-of-domain guard: when zero tours matched lexically, require the top semantic match
        // to clear the stronger confidence bar so irrelevant queries return empty (MSG64).
        if (!hasLexicalMatches && topScore < scoring.StrongSemanticMinScore)
        {
            return [];
        }

        double dynamicCutoff = Math.Max(scoring.MinCosineScore, topScore - scoring.RelativeScoreMargin);
        return ordered
            .Where(match => match.Score >= dynamicCutoff)
            .ToArray();
    }

    public static TourHybridFusionResult Fuse(
        IReadOnlyList<long> lexicalOrderedTourIds,
        IReadOnlyList<TourSemanticMatch> gatedSemanticMatches,
        IReadOnlyDictionary<long, TourHybridCandidateMeta> candidateMetadata,
        TourHybridScoringConfig scoring)
    {
        ArgumentNullException.ThrowIfNull(lexicalOrderedTourIds);
        ArgumentNullException.ThrowIfNull(gatedSemanticMatches);
        ArgumentNullException.ThrowIfNull(candidateMetadata);
        ArgumentNullException.ThrowIfNull(scoring);

        var scores = new Dictionary<long, double>();

        for (int index = 0; index < lexicalOrderedTourIds.Count; index++)
        {
            long tourId = lexicalOrderedTourIds[index];
            if (!candidateMetadata.ContainsKey(tourId))
            {
                continue;
            }

            double contribution = scoring.LexicalWeight / (scoring.RrfK + index + 1);
            scores[tourId] = scores.GetValueOrDefault(tourId) + contribution;
        }

        for (int index = 0; index < gatedSemanticMatches.Count; index++)
        {
            long tourId = gatedSemanticMatches[index].TourId;
            if (!candidateMetadata.ContainsKey(tourId))
            {
                continue;
            }

            double contribution = scoring.SemanticWeight / (scoring.RrfK + index + 1);
            scores[tourId] = scores.GetValueOrDefault(tourId) + contribution;
        }

        long[] ranked = scores.Keys
            .OrderByDescending(tourId => scores[tourId])
            .ThenBy(tourId => candidateMetadata[tourId].RawAverage is null)
            .ThenByDescending(tourId => candidateMetadata[tourId].RawAverage)
            .ThenBy(tourId => candidateMetadata[tourId].Title, CaseAccentInsensitiveTitleComparer.Instance)
            .ThenBy(tourId => tourId)
            .ToArray();

        return new TourHybridFusionResult(ranked, scores);
    }

    private sealed class CaseAccentInsensitiveTitleComparer : IComparer<string>
    {
        public static readonly CaseAccentInsensitiveTitleComparer Instance = new();

        public int Compare(string? x, string? y) =>
            VietnameseInvariantCompare.Compare(
                x ?? string.Empty,
                y ?? string.Empty,
                CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
    }
}