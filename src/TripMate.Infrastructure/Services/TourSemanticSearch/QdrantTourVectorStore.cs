using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.Extensions.Options;

using TripMate.Application.Features.Tours.SemanticSearch;

namespace TripMate.Infrastructure.Services.TourSemanticSearch;

/// <summary>
/// Production Qdrant vector store adapter. Caches collection validation/creation after startup,
/// queries with HNSW top-K and score threshold (no 256-tour cap), and supports batched upserts,
/// batched deletes, and paginated manifest scrolling for reconciliation.
/// </summary>
public sealed class QdrantTourVectorStore : ITourVectorStore, IDisposable
{
    private const int UpsertChunkSize = 64;
    private const int DeleteChunkSize = 128;
    private const int ScrollPageSize = 256;

    private readonly HttpClient _client;
    private readonly string _collection;
    private readonly SemaphoreSlim _collectionLock = new(1, 1);
    private volatile bool _collectionEnsured;

    public QdrantTourVectorStore(HttpClient client, IOptions<TourSemanticSearchOptions> options)
        : this(client, options.Value.CollectionName)
    {
    }

    public QdrantTourVectorStore(HttpClient client, string collectionName)
    {
        if (string.IsNullOrWhiteSpace(collectionName)
            || collectionName.Length > 128
            || collectionName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
        {
            throw new ArgumentException("A valid Qdrant collection name is required.", nameof(collectionName));
        }

        _client = client;
        _collection = collectionName;
    }

    public async Task EnsureCollectionAsync(CancellationToken cancellationToken)
    {
        if (_collectionEnsured)
        {
            return;
        }

        await _collectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_collectionEnsured)
            {
                return;
            }

            using var getResponse = await _client.GetAsync($"collections/{_collection}", cancellationToken);
            if (getResponse.StatusCode == HttpStatusCode.NotFound)
            {
                using var createResponse = await _client.PutAsJsonAsync(
                    $"collections/{_collection}",
                    new
                    {
                        vectors = new
                        {
                            size = TourSemanticModel.Dimensions,
                            distance = "Cosine",
                        },
                    },
                    cancellationToken);

                if (createResponse.StatusCode != HttpStatusCode.Conflict)
                {
                    createResponse.EnsureSuccessStatusCode();
                }

                // Verify the created or concurrently created collection contract.
                using var verifyResponse = await _client.GetAsync($"collections/{_collection}", cancellationToken);
                verifyResponse.EnsureSuccessStatusCode();
                await ValidateCollectionConfigAsync(verifyResponse, cancellationToken);
            }
            else
            {
                getResponse.EnsureSuccessStatusCode();
                await ValidateCollectionConfigAsync(getResponse, cancellationToken);
            }

            _collectionEnsured = true;
        }
        finally
        {
            _collectionLock.Release();
        }
    }

    public async Task<IReadOnlyList<TourSemanticMatch>> SearchTopKAsync(
        float[] queryVector,
        int topK,
        double minScore,
        CancellationToken cancellationToken)
    {
        if (!TourSemanticModel.IsValidVector(queryVector))
        {
            throw new InvalidDataException("Query vector violates the pinned vector contract.");
        }

        await EnsureCollectionAsync(cancellationToken);
        using var response = await _client.PostAsJsonAsync(
            $"collections/{_collection}/points/query",
            new
            {
                query = queryVector,
                limit = topK,
                score_threshold = minScore,
                with_payload = true,
                with_vector = false,
            },
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            _collectionEnsured = false;
            throw new InvalidDataException("Qdrant collection is missing.");
        }

        response.EnsureSuccessStatusCode();
        using var body = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);

        try
        {
            var bestByTourId = new Dictionary<long, double>();
            foreach (JsonElement point in body.RootElement.GetProperty("result").GetProperty("points").EnumerateArray())
            {
                long tourId = point.GetProperty("id").GetInt64();
                double score = point.GetProperty("score").GetDouble();
                if (tourId <= 0 || !double.IsFinite(score))
                {
                    continue;
                }

                if (!point.TryGetProperty("payload", out JsonElement payload)
                    || payload.ValueKind != JsonValueKind.Object
                    || !payload.TryGetProperty("model_version", out JsonElement versionElement)
                    || versionElement.GetString() != TourSemanticModel.IndexContractVersion)
                {
                    continue;
                }

                if (!bestByTourId.TryGetValue(tourId, out double existing) || score > existing)
                {
                    bestByTourId[tourId] = score;
                }
            }

            return bestByTourId
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key)
                .Select(pair => new TourSemanticMatch(pair.Key, pair.Value))
                .ToArray();
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Malformed Qdrant query response.", exception);
        }
    }

    public async Task UpsertBatchAsync(
        IReadOnlyList<TourVectorPoint> points,
        CancellationToken cancellationToken)
    {
        if (points.Count == 0)
        {
            return;
        }

        await EnsureCollectionAsync(cancellationToken);
        foreach (TourVectorPoint[] chunk in points.Chunk(UpsertChunkSize))
        {
            using var response = await _client.PutAsJsonAsync(
                $"collections/{_collection}/points?wait=true",
                new
                {
                    points = chunk.Select(point => new
                    {
                        id = point.TourId,
                        vector = point.Vector,
                        payload = new
                        {
                            fingerprint = point.Fingerprint,
                            model_version = point.ModelVersion,
                        },
                    }).ToArray(),
                },
                cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _collectionEnsured = false;
            }

            response.EnsureSuccessStatusCode();
        }
    }

    public async Task DeleteBatchAsync(
        IReadOnlyList<long> tourIds,
        CancellationToken cancellationToken)
    {
        if (tourIds.Count == 0)
        {
            return;
        }

        await EnsureCollectionAsync(cancellationToken);
        foreach (long[] chunk in tourIds.Distinct().Chunk(DeleteChunkSize))
        {
            using var response = await _client.PostAsJsonAsync(
                $"collections/{_collection}/points/delete?wait=true",
                new { points = chunk },
                cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _collectionEnsured = false;
                return;
            }

            response.EnsureSuccessStatusCode();
        }
    }

    public async Task<IReadOnlyDictionary<long, IndexedTourPointState>> ScrollManifestAsync(
        CancellationToken cancellationToken)
    {
        await EnsureCollectionAsync(cancellationToken);
        var manifest = new Dictionary<long, IndexedTourPointState>();
        object? nextOffset = null;

        while (true)
        {
            object requestBody = nextOffset is null
                ? new { limit = ScrollPageSize, with_payload = true, with_vector = false }
                : new { limit = ScrollPageSize, offset = nextOffset, with_payload = true, with_vector = false };

            using var response = await _client.PostAsJsonAsync(
                $"collections/{_collection}/points/scroll",
                requestBody,
                cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _collectionEnsured = false;
                throw new InvalidDataException("Qdrant collection is missing during scroll.");
            }

            response.EnsureSuccessStatusCode();
            using var body = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);

            try
            {
                JsonElement result = body.RootElement.GetProperty("result");
                foreach (JsonElement point in result.GetProperty("points").EnumerateArray())
                {
                    if (!point.TryGetProperty("id", out JsonElement idElement)
                        || idElement.ValueKind != JsonValueKind.Number
                        || !idElement.TryGetInt64(out long tourId)
                        || tourId <= 0)
                    {
                        continue;
                    }

                    string fingerprint = string.Empty;
                    string modelVersion = string.Empty;
                    if (point.TryGetProperty("payload", out JsonElement payload)
                        && payload.ValueKind == JsonValueKind.Object)
                    {
                        if (payload.TryGetProperty("fingerprint", out JsonElement fpElement)
                            && fpElement.ValueKind == JsonValueKind.String)
                        {
                            fingerprint = fpElement.GetString() ?? string.Empty;
                        }

                        if (payload.TryGetProperty("model_version", out JsonElement verElement)
                            && verElement.ValueKind == JsonValueKind.String)
                        {
                            modelVersion = verElement.GetString() ?? string.Empty;
                        }
                    }

                    manifest[tourId] = new IndexedTourPointState(fingerprint, modelVersion);
                }

                if (!result.TryGetProperty("next_page_offset", out JsonElement nextElement)
                    || nextElement.ValueKind == JsonValueKind.Null)
                {
                    break;
                }

                nextOffset = nextElement.ValueKind switch
                {
                    JsonValueKind.Number => nextElement.GetInt64(),
                    JsonValueKind.String => nextElement.GetString(),
                    _ => null,
                };
                if (nextOffset is null)
                {
                    break;
                }
            }
            catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
            {
                throw new InvalidDataException("Malformed Qdrant scroll response.", exception);
            }
        }

        return manifest;
    }

    private static async Task ValidateCollectionConfigAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        try
        {
            JsonElement vectors = document.RootElement
                .GetProperty("result")
                .GetProperty("config")
                .GetProperty("params")
                .GetProperty("vectors");
            if (vectors.GetProperty("size").GetInt32() != TourSemanticModel.Dimensions
                || vectors.GetProperty("distance").GetString() != "Cosine")
            {
                throw new InvalidDataException("Qdrant collection must use 384-dimensional Cosine vectors.");
            }
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Malformed Qdrant collection configuration.", exception);
        }
    }

    public void Dispose() => _collectionLock.Dispose();
}