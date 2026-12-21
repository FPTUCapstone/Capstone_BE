using System.Net.Http.Json;

using TripMate.Application.Features.Tours.SemanticSearch;

namespace TripMate.Infrastructure.Services.TourSemanticSearch;

public sealed class HttpTourEmbeddingClient(HttpClient client) : ITourEmbeddingClient
{
    private const int MaxBatchSize = 64;

    public async Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(
            "embed",
            new { text, kind = "query" },
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<SingleEmbeddingResponse>(cancellationToken)
            ?? throw new InvalidDataException("Empty embedding response.");
        if (payload.ModelVersion != TourSemanticModel.EmbeddingModelVersion
            || !TourSemanticModel.IsValidVector(payload.Vector))
        {
            throw new InvalidDataException("Embedding query response violates the pinned model contract.");
        }

        return payload.Vector;
    }

    public async Task<IReadOnlyList<float[]>> EmbedPassagesAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken)
    {
        if (texts.Count == 0)
        {
            return [];
        }

        var results = new List<float[]>(texts.Count);
        foreach (string[] chunk in texts.Chunk(MaxBatchSize))
        {
            using var response = await client.PostAsJsonAsync(
                "embed-batch",
                new { texts = chunk, kind = "passage" },
                cancellationToken);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<BatchEmbeddingResponse>(cancellationToken)
                ?? throw new InvalidDataException("Empty batch embedding response.");
            if (payload.ModelVersion != TourSemanticModel.EmbeddingModelVersion
                || payload.Vectors is null
                || payload.Vectors.Count != chunk.Length
                || payload.Vectors.Any(vector => !TourSemanticModel.IsValidVector(vector)))
            {
                throw new InvalidDataException("Batch embedding response violates the pinned model contract.");
            }

            results.AddRange(payload.Vectors);
        }

        return results;
    }

    private sealed record SingleEmbeddingResponse(float[] Vector, string ModelVersion);

    private sealed record BatchEmbeddingResponse(List<float[]>? Vectors, string ModelVersion);
}