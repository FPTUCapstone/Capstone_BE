namespace TripMate.Application.Features.Tours.SemanticSearch;

public sealed record TourSemanticMatch(long TourId, double Score);

public sealed record TourSemanticRetrievalResult(
    bool IsAvailable,
    IReadOnlyList<TourSemanticMatch> Matches,
    string? FailureCode = null)
{
    public static TourSemanticRetrievalResult Available(IReadOnlyList<TourSemanticMatch> matches) =>
        new(true, matches, null);

    public static TourSemanticRetrievalResult Unavailable(string failureCode) =>
        new(false, [], failureCode);
}

public sealed record TourVectorPoint(
    long TourId,
    float[] Vector,
    string Fingerprint,
    string ModelVersion);

public sealed record IndexedTourPointState(string Fingerprint, string ModelVersion);

public sealed record TourHybridScoringConfig(
    double MinCosineScore,
    double RelativeScoreMargin,
    double StrongSemanticMinScore,
    int RrfK,
    double LexicalWeight,
    double SemanticWeight)
{
    public static readonly TourHybridScoringConfig Default = new(
        MinCosineScore: 0.80,
        RelativeScoreMargin: 0.04,
        StrongSemanticMinScore: 0.825,
        RrfK: 60,
        LexicalWeight: 1.15,
        SemanticWeight: 1.0);
}

/// <summary>
/// Production query-time semantic retrieval port used by <c>SearchToursQueryHandler</c>.
/// Implementations must never throw on transient dependency faults; they return
/// <see cref="TourSemanticRetrievalResult.Unavailable"/> so search degrades cleanly to SQL lexical.
/// </summary>
public interface ITourSemanticSearchProvider
{
    bool IsEnabled { get; }

    TourHybridScoringConfig Scoring { get; }

    Task<TourSemanticRetrievalResult> RetrieveCandidatesAsync(
        string normalizedKeyword,
        CancellationToken cancellationToken);
}

/// <summary>
/// Batch-capable production embedding client talking to the pinned multilingual-e5-small service.
/// </summary>
public interface ITourEmbeddingClient
{
    Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken);

    Task<IReadOnlyList<float[]>> EmbedPassagesAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken);
}

/// <summary>
/// Production Qdrant vector store port supporting HNSW top-K query, batched upserts/deletes,
/// and paginated manifest scroll for full reconciliation.
/// </summary>
public interface ITourVectorStore
{
    Task EnsureCollectionAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<TourSemanticMatch>> SearchTopKAsync(
        float[] queryVector,
        int topK,
        double minScore,
        CancellationToken cancellationToken);

    Task UpsertBatchAsync(
        IReadOnlyList<TourVectorPoint> points,
        CancellationToken cancellationToken);

    Task DeleteBatchAsync(
        IReadOnlyList<long> tourIds,
        CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<long, IndexedTourPointState>> ScrollManifestAsync(
        CancellationToken cancellationToken);
}