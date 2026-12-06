using System.Globalization;
using System.Text;
using System.Text.Json;

using TripMate.Domain.Constants;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// Produces the InterestTags ranking signal, the only traveler-profile preference consumed by
/// scheduling in TM-213. Null, empty, whitespace, and malformed JSON degrade to no tokens; input
/// length does not affect parsing. Each distinct matching interest adds 100 across category and tags.
/// The result affects ranking only: it does not filter candidates or enforce feasibility, budget,
/// or opening hours, and it performs no AI, semantic-similarity, or CSP optimization.
/// </summary>
internal static class TravelerPreferenceScoring
{
    /// <summary>
    /// Parses normalized ordinal preference tokens, degrading unusable JSON to an empty set without
    /// applying any length-based rejection.
    /// </summary>
    internal static HashSet<string> ParsePreferenceTokens(string? interestTagsJson)
    {
        if (string.IsNullOrWhiteSpace(interestTagsJson))
        {
            return [];
        }

        try
        {
            var tags = JsonSerializer.Deserialize<string[]>(interestTagsJson) ?? [];
            return tags
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(NormalizePoiPreferenceToken)
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Calculates the ranking-only score, counting each matching interest once across category and tags.
    /// </summary>
    internal static int CalculatePreferenceScore(
        PointOfInterest poi,
        IReadOnlySet<string> preferenceTokens)
    {
        var normalizedCategory = NormalizePoiPreferenceToken(poi.Category.Name);
        var categoryScore = preferenceTokens.Contains(normalizedCategory)
            ? 100
            : 0;
        var tagScore = poi.PoiTags
            .Select(mapping => NormalizePoiPreferenceToken(mapping.Tag.Name))
            .Where(tag => tag.Length > 0 && tag != normalizedCategory)
            .Distinct(StringComparer.Ordinal)
            .Count(preferenceTokens.Contains) * 100;
        return categoryScore + tagScore;
    }

    /// <summary>
    /// Keeps legacy interest aliases stable and normalizes detailed dictionary tags for ranking.
    /// </summary>
    internal static string NormalizePoiPreferenceToken(string value) =>
        NormalizePreferenceToken(value).Replace('đ', 'd') switch
        {
            "food & drink" or "food and drink" => "culinary",
            var token => token,
        };

    /// <summary>
    /// Folds case and diacritics, then maps Vietnamese interest/tag names (InterestTagAliases) and Vietnamese
    /// POI category names (PoiCategoryNames) to the English key, so "Biển" and "Bãi biển" both become "beach".
    /// Names without an alias keep the plain folded form.
    /// </summary>
    internal static string NormalizePreferenceToken(string value)
    {
        var alias = InterestTagAliases.ToKey(value);
        if (alias is not null)
        {
            return alias;
        }

        if (PoiCategoryNames.TryGetVietnameseCanonical(value, out var canonicalCategory))
        {
            return canonicalCategory.ToLowerInvariant();
        }

        return new string(value
            .Trim()
            .Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character)
                != UnicodeCategory.NonSpacingMark)
            .ToArray())
        .ToLowerInvariant();
    }
}