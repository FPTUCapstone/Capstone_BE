namespace TripMate.Application.Features.Tours.SemanticSearch;

public sealed class TourSemanticSearchOptions
{
    public const string SectionName = "TourSemanticSearch";
    public const string DefaultCollectionName = "tripmate_tours_v2";

    public bool Enabled { get; set; }

    public string EmbeddingUrl { get; set; } = string.Empty;

    public string QdrantUrl { get; set; } = string.Empty;

    public string? QdrantApiKey { get; set; }

    public string CollectionName { get; set; } = DefaultCollectionName;

    public int QueryTimeoutSeconds { get; set; } = 3;

    public int SyncTimeoutSeconds { get; set; } = 30;

    public int TopK { get; set; } = 100;

    public double MinCosineScore { get; set; } = 0.80;

    public double RelativeScoreMargin { get; set; } = 0.04;

    public double StrongSemanticMinScore { get; set; } = 0.825;

    public int RrfK { get; set; } = 60;

    public double LexicalWeight { get; set; } = 1.15;

    public double SemanticWeight { get; set; } = 1.0;

    public bool SyncWorkerEnabled { get; set; } = true;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(2);

    public int BatchSize { get; set; } = 32;

    public TimeSpan ReconciliationInterval { get; set; } = TimeSpan.FromMinutes(10);

    public TourHybridScoringConfig ToScoringConfig() => new(
        MinCosineScore,
        RelativeScoreMargin,
        StrongSemanticMinScore,
        RrfK,
        LexicalWeight,
        SemanticWeight);
}