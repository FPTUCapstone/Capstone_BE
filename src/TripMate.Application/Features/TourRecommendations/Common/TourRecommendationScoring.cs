using System.Globalization;
using System.Text;

using TripMate.Application.Features.TourRecommendations.Refresh;
using TripMate.Application.Features.Traveler.Preferences.Common;

namespace TripMate.Application.Features.TourRecommendations.Common;

internal static class TourRecommendationScoring
{
    private const decimal InterestWeight = 40m;
    private const decimal DestinationWeight = 20m;
    private const decimal DateWeight = 15m;
    private const decimal BudgetWeight = 15m;
    private const decimal HistoryWeight = 10m;
    private const decimal PaceWeight = 10m;
    private const decimal TransportWeight = 10m;
    private const decimal DietWeight = 10m;
    private const decimal MinimumEffectiveThreshold = 80m;
    private const decimal UmbrellaMatchCredit = 0.85m;

    internal static string[] ParseTravelerInterests(string? json) =>
        TravelerPreferenceMapping.ParseKeys(json)
            .Select(InterestOptionCatalog.GeneralInterestToken)
            .Where(token => token.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    internal static TourRecommendationScore Calculate(TourRecommendationScoreInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var travelerInterests = NormalizeTokens(input.TravelerInterestTokens);
        var candidateInterests = NormalizeTokens(input.CandidateInterestTokens);
        var history = NormalizeTokens(input.CompletedHistoryTokens);
        var candidateHistory = NormalizeTokens(input.CandidateHistoryTokens);
        var destinations = NormalizeTokens(input.CandidateDestinations);
        string? requestedDestination = NormalizeOptional(input.RequestedDestination);

        decimal interestSimilarity = CalculateInterestSimilarity(travelerInterests, candidateInterests);
        decimal weightedScore = InterestWeight * interestSimilarity;
        decimal activeWeight = InterestWeight;
        var reasons = new List<string>(5);

        if (interestSimilarity > 0m)
        {
            reasons.Add("Interest tags");
        }

        if (requestedDestination is not null)
        {
            bool matches = destinations.Contains(requestedDestination, StringComparer.Ordinal);
            activeWeight += DestinationWeight;
            if (matches)
            {
                weightedScore += DestinationWeight;
                reasons.Add("Destination");
            }
        }

        if (input.HasDateCriteria)
        {
            activeWeight += DateWeight;
            if (input.DateMatches)
            {
                weightedScore += DateWeight;
                reasons.Add("Date");
            }
        }

        if (input.MinBudget.HasValue || input.MaxBudget.HasValue)
        {
            activeWeight += BudgetWeight;
            bool withinMinimum = !input.MinBudget.HasValue || input.CandidatePrice >= input.MinBudget.Value;
            bool withinMaximum = !input.MaxBudget.HasValue || input.CandidatePrice <= input.MaxBudget.Value;
            if (withinMinimum && withinMaximum)
            {
                weightedScore += BudgetWeight;
                reasons.Add("Budget");
            }
        }

        if (history.Count > 0)
        {
            activeWeight += HistoryWeight;
            decimal similarity = JaccardNormalized(history, candidateHistory);
            weightedScore += HistoryWeight * similarity;
            if (similarity > 0)
            {
                reasons.Add("Trip history");
            }
        }

        string? travelerPace = NormalizeOptional(input.TravelerPace);
        string? candidatePace = NormalizeOptional(input.CandidatePace);
        if (travelerPace is not null && candidatePace is not null)
        {
            activeWeight += PaceWeight;
            if (string.Equals(travelerPace, candidatePace, StringComparison.Ordinal))
            {
                weightedScore += PaceWeight;
                reasons.Add("Pace");
            }
        }

        var travelerTransport = NormalizeTokens(input.TravelerTransportTokens ?? []);
        var candidateTransport = NormalizeTokens(input.CandidateTransportTokens ?? []);
        if (travelerTransport.Count > 0 && candidateTransport.Count > 0)
        {
            activeWeight += TransportWeight;
            // A tour only needs to support one transport mode the traveler can use, so any
            // overlap counts as a full match rather than diluting the score like Jaccard would.
            bool anyOverlap = travelerTransport.Intersect(candidateTransport, StringComparer.Ordinal).Any();
            if (anyOverlap)
            {
                weightedScore += TransportWeight;
                reasons.Add("Transport");
            }
        }

        var travelerDiet = NormalizeTokens(input.TravelerDietTokens ?? []);
        var candidateDiet = NormalizeTokens(input.CandidateDietTokens ?? []);
        if (travelerDiet.Count > 0 && candidateDiet.Count > 0)
        {
            activeWeight += DietWeight;
            // Same any-overlap rationale as Transport: the tour needs to accommodate at least
            // one of the traveler's stated dietary needs, not all of them simultaneously.
            bool anyOverlap = travelerDiet.Intersect(candidateDiet, StringComparer.Ordinal).Any();
            if (anyOverlap)
            {
                weightedScore += DietWeight;
                reasons.Add("Diet");
            }
        }

        decimal score = decimal.Round(
            weightedScore / activeWeight * 100m,
            2,
            MidpointRounding.AwayFromZero);
        return new TourRecommendationScore(score, reasons);
    }

    internal static bool Qualifies(decimal score, decimal configuredThreshold) =>
        score > Math.Max(configuredThreshold, MinimumEffectiveThreshold);

    internal static decimal CalculateInterestSimilarity(
        IReadOnlyCollection<string> travelerInterests,
        IReadOnlyCollection<string> candidateInterests)
    {
        if (travelerInterests.Count == 0 || candidateInterests.Count == 0)
        {
            return 0m;
        }

        var candidateSet = candidateInterests.ToHashSet(StringComparer.Ordinal);
        decimal matchedWeight = 0m;
        foreach (string token in travelerInterests)
        {
            if (candidateSet.Contains(token))
            {
                matchedWeight += 1m;
            }
            else
            {
                string? umbrella = TourRecommendationCandidateReader.ResolveCanonicalInterestKey(token);
                if (umbrella is not null && candidateSet.Contains(umbrella))
                {
                    matchedWeight += UmbrellaMatchCredit;
                }
            }
        }

        if (matchedWeight <= 0m)
        {
            return 0m;
        }

        // A tour with only one theme still covers just half of a two-interest profile.
        decimal coverage = matchedWeight / travelerInterests.Count;
        return (decimal)Math.Sqrt((double)coverage);
    }

    internal static decimal Jaccard(
        IEnumerable<string> left,
        IEnumerable<string> right) =>
        JaccardNormalized(NormalizeTokens(left), NormalizeTokens(right));

    internal static IReadOnlyList<string> NormalizeTokens(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(NormalizeToken)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static decimal JaccardNormalized(
        IReadOnlyCollection<string> left,
        IReadOnlyCollection<string> right)
    {
        if (left.Count == 0 && right.Count == 0)
        {
            return 0m;
        }

        int intersection = left.Intersect(right, StringComparer.Ordinal).Count();
        int union = left.Union(right, StringComparer.Ordinal).Count();
        return (decimal)intersection / union;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : NormalizeToken(value);

    private static string NormalizeToken(string value) =>
        new string(value
            .Trim()
            .Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character)
                != UnicodeCategory.NonSpacingMark)
            .ToArray())
        .ToLowerInvariant()
        .Replace('đ', 'd');
}
