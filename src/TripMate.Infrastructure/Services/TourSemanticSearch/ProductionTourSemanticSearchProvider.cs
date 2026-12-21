using System.Text.Json;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TripMate.Application.Features.Tours.SemanticSearch;

namespace TripMate.Infrastructure.Services.TourSemanticSearch;

public sealed class ProductionTourSemanticSearchProvider(
    IOptions<TourSemanticSearchOptions> options,
    ITourEmbeddingClient embeddingClient,
    ITourVectorStore vectorStore,
    ILogger<ProductionTourSemanticSearchProvider> logger) : ITourSemanticSearchProvider
{
    public bool IsEnabled => options.Value.Enabled;

    public TourHybridScoringConfig Scoring => options.Value.ToScoringConfig();

    public async Task<TourSemanticRetrievalResult> RetrieveCandidatesAsync(
        string normalizedKeyword,
        CancellationToken cancellationToken)
    {
        TourSemanticSearchOptions settings = options.Value;
        if (!settings.Enabled)
        {
            return TourSemanticRetrievalResult.Unavailable("SemanticSearch.Disabled");
        }

        if (string.IsNullOrWhiteSpace(normalizedKeyword))
        {
            return TourSemanticRetrievalResult.Available([]);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(settings.QueryTimeoutSeconds));

        try
        {
            float[] vector = await embeddingClient.EmbedQueryAsync(normalizedKeyword, timeoutCts.Token);
            if (!TourSemanticModel.IsValidVector(vector))
            {
                logger.LogWarning("Tour semantic search returned an invalid query vector; falling back to SQL lexical.");
                return TourSemanticRetrievalResult.Unavailable("SemanticSearch.InvalidVector");
            }

            IReadOnlyList<TourSemanticMatch> matches = await vectorStore.SearchTopKAsync(
                vector,
                settings.TopK,
                settings.MinCosineScore,
                timeoutCts.Token);
            return TourSemanticRetrievalResult.Available(matches);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning(
                "Tour semantic search timed out after {TimeoutSeconds}s; falling back to SQL lexical.",
                settings.QueryTimeoutSeconds);
            return TourSemanticRetrievalResult.Unavailable("SemanticSearch.Timeout");
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidDataException)
        {
            // Never log raw query text; record only safe failure class.
            logger.LogWarning(
                "Tour semantic search dependency failed with {ExceptionType}; falling back to SQL lexical.",
                exception.GetType().Name);
            return TourSemanticRetrievalResult.Unavailable("SemanticSearch.DependencyUnavailable");
        }
    }
}