using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>The score produced for one candidate Tour in a search-request snapshot.</summary>
public sealed class TourRecommendationLog : BaseEntity
{
    public const decimal MinimumEffectiveThreshold = 80m;

    private TourRecommendationLog()
    {
    }

    public long SearchRequestId { get; private set; }

    public TourSearchRequest SearchRequest { get; private set; } = null!;

    public long TourId { get; private set; }

    public Tour Tour { get; private set; } = null!;

    public decimal SimilarityScore { get; private set; }

    public bool IsRecommended { get; private set; }

    public DateTimeOffset RecommendedAtUtc { get; private set; }

    /// <summary>JSON array of strings (e.g. ["Destination","Budget"]); null for rows written before this column existed.</summary>
    public string? MatchingReasonsJson { get; private set; }

    internal static TourRecommendationLog Create(
        TourSearchRequest searchRequest,
        long tourId,
        decimal similarityScore,
        decimal configuredThreshold,
        DateTimeOffset recommendedAtUtc,
        IReadOnlyList<string>? matchingReasons = null)
    {
        ArgumentNullException.ThrowIfNull(searchRequest);
        return Create(searchRequest.Id, searchRequest, tourId, similarityScore, configuredThreshold, recommendedAtUtc, matchingReasons);
    }

    public static TourRecommendationLog CreateForPersistedSnapshot(
        long searchRequestId,
        long tourId,
        decimal similarityScore,
        decimal configuredThreshold,
        DateTimeOffset recommendedAtUtc,
        IReadOnlyList<string>? matchingReasons = null)
    {
        if (searchRequestId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(searchRequestId));
        }

        return Create(searchRequestId, null, tourId, similarityScore, configuredThreshold, recommendedAtUtc, matchingReasons);
    }

    private static TourRecommendationLog Create(
        long searchRequestId,
        TourSearchRequest? searchRequest,
        long tourId,
        decimal similarityScore,
        decimal configuredThreshold,
        DateTimeOffset recommendedAtUtc,
        IReadOnlyList<string>? matchingReasons)
    {
        if (tourId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tourId));
        }

        if (similarityScore is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(similarityScore));
        }

        decimal effectiveThreshold = Math.Max(configuredThreshold, MinimumEffectiveThreshold);
        return new TourRecommendationLog
        {
            SearchRequestId = searchRequestId,
            SearchRequest = searchRequest!,
            TourId = tourId,
            SimilarityScore = similarityScore,
            IsRecommended = similarityScore > effectiveThreshold,
            RecommendedAtUtc = recommendedAtUtc.ToUniversalTime(),
            MatchingReasonsJson = matchingReasons is { Count: > 0 }
                ? System.Text.Json.JsonSerializer.Serialize(matchingReasons)
                : null,
        };
    }

    public IReadOnlyList<string> MatchingReasons => DeserializeMatchingReasons(MatchingReasonsJson);

    /// <summary>
    /// Shared by callers that project <see cref="MatchingReasonsJson"/> through an anonymous type
    /// instead of materializing this entity (EF Core cannot translate an instance property into SQL).
    /// </summary>
    public static IReadOnlyList<string> DeserializeMatchingReasons(string? json) =>
        string.IsNullOrEmpty(json)
            ? []
            : System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? [];
}