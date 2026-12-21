using System.Net;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using TripMate.Application.Features.Tours.SemanticSearch;
using TripMate.Infrastructure.Services.TourSemanticSearch;

namespace TripMate.Infrastructure.UnitTests.Services;

public sealed class TourSemanticSearchAdapterTests
{
    private static float[] UnitVector()
    {
        var v = new float[TourSemanticModel.Dimensions];
        v[0] = 1f;
        return v;
    }

    [Fact]
    public async Task EmbeddingClient_EmbedsQueryAndBatchPassagesAndRejectsWrongModel()
    {
        var vector = UnitVector();
        var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/embed-batch", StringComparison.Ordinal))
            {
                return OkJson(new { vectors = new[] { vector, vector }, modelVersion = TourSemanticModel.EmbeddingModelVersion });
            }

            return OkJson(new { vector, modelVersion = TourSemanticModel.EmbeddingModelVersion });
        });

        var client = new HttpTourEmbeddingClient(new HttpClient(handler) { BaseAddress = new Uri("http://embedding:8000/") });

        (await client.EmbedQueryAsync("biển đà nẵng", CancellationToken.None)).Should().HaveCount(384);
        var batch = await client.EmbedPassagesAsync(["Tour 1", "Tour 2"], CancellationToken.None);
        batch.Should().HaveCount(2);

        var badHandler = new StubHandler(_ => OkJson(new { vector, modelVersion = "wrong-model" }));
        var badClient = new HttpTourEmbeddingClient(new HttpClient(badHandler) { BaseAddress = new Uri("http://embedding:8000/") });
        await badClient.Invoking(c => c.EmbedQueryAsync("biển", CancellationToken.None))
            .Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public async Task QdrantStore_CachesCollectionCheck_CreatesIfMissing_QueriesHnswAndScrollsAllPages()
    {
        bool collectionExists = false;
        int getCollectionCalls = 0;
        string? capturedQueryPayload = null;
        var handler = new StubHandler(request =>
        {
            string path = request.RequestUri!.PathAndQuery;
            if (request.Method == HttpMethod.Get && path == "/collections/tripmate_tours_v2")
            {
                getCollectionCalls++;
                return collectionExists
                    ? OkJson(new { result = new { config = new { @params = new { vectors = new { size = 384, distance = "Cosine" } } } } })
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Put && path == "/collections/tripmate_tours_v2")
            {
                collectionExists = true;
                return OkJson(new { result = true });
            }

            if (request.Method == HttpMethod.Post && path == "/collections/tripmate_tours_v2/points/query")
            {
                capturedQueryPayload = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return OkJson(new
                {
                    result = new
                    {
                        points = new object[]
                        {
                            new { id = 10, score = 0.91, payload = new { fingerprint = "fp10", model_version = TourSemanticModel.IndexContractVersion } },
                            new { id = 11, score = 0.89, payload = new { fingerprint = "fp11", model_version = "stale-v1" } },
                        },
                    },
                });
            }

            if (request.Method == HttpMethod.Post && path == "/collections/tripmate_tours_v2/points/scroll")
            {
                string body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                bool secondPage = body.Contains("\"offset\":10", StringComparison.Ordinal);
                return secondPage
                    ? OkJson(new
                    {
                        result = new
                        {
                            next_page_offset = (long?)null,
                            points = new[] { new { id = 20, payload = new { fingerprint = "fp20", model_version = TourSemanticModel.IndexContractVersion } } },
                        },
                    })
                    : OkJson(new
                    {
                        result = new
                        {
                            next_page_offset = (long?)10,
                            points = new[] { new { id = 10, payload = new { fingerprint = "fp10", model_version = TourSemanticModel.IndexContractVersion } } },
                        },
                    });
            }

            return OkJson(new { result = new { status = "completed" } });
        });

        using var store = new QdrantTourVectorStore(new HttpClient(handler) { BaseAddress = new Uri("http://qdrant:6333/") }, "tripmate_tours_v2");

        var first = await store.SearchTopKAsync(UnitVector(), 100, 0.78, CancellationToken.None);
        var second = await store.SearchTopKAsync(UnitVector(), 100, 0.78, CancellationToken.None);

        first.Should().Equal(new TourSemanticMatch(10, 0.91));
        second.Should().Equal(new TourSemanticMatch(10, 0.91));
        getCollectionCalls.Should().Be(2, "initial 404 check + post-create verification only; subsequent queries use cached readiness");
        capturedQueryPayload.Should().Contain("\"limit\":100").And.Contain("\"score_threshold\":0.78").And.NotContain("\"exact\":true");

        var manifest = await store.ScrollManifestAsync(CancellationToken.None);
        manifest.Keys.Should().BeEquivalentTo([10L, 20L]);
        manifest[20L].Fingerprint.Should().Be("fp20");
    }

    [Fact]
    public async Task Provider_ReturnsUnavailableOnDependencyFaultWithoutThrowing()
    {
        var options = Options.Create(new TourSemanticSearchOptions
        {
            Enabled = true,
            EmbeddingUrl = "http://embedding:8000",
            QdrantUrl = "http://qdrant:6333",
            QueryTimeoutSeconds = 2,
        });
        var failingEmbedding = new FailingEmbeddingClient();
        using var store = new QdrantTourVectorStore(new HttpClient(new StubHandler(_ => OkJson(new { }))) { BaseAddress = new Uri("http://qdrant:6333/") }, "tripmate_tours_v2");

        var provider = new ProductionTourSemanticSearchProvider(
            options,
            failingEmbedding,
            store,
            NullLogger<ProductionTourSemanticSearchProvider>.Instance);

        var result = await provider.RetrieveCandidatesAsync("nghỉ dưỡng biển", CancellationToken.None);
        result.IsAvailable.Should().BeFalse();
        result.FailureCode.Should().Be("SemanticSearch.DependencyUnavailable");
    }

    [Fact]
    public void OptionsValidator_AcceptsContainerUrlsAndCustomCollection_AndSkipsWhenDisabled()
    {
        var validator = new TourSemanticSearchOptionsValidator();
        validator.Validate(null, new TourSemanticSearchOptions { Enabled = false }).Succeeded.Should().BeTrue();
        validator.Validate(null, new TourSemanticSearchOptions
        {
            Enabled = true,
            EmbeddingUrl = "http://embedding:8000",
            QdrantUrl = "http://qdrant:6333",
            CollectionName = "tripmate_tours_v2",
        }).Succeeded.Should().BeTrue();
        validator.Validate(null, new TourSemanticSearchOptions
        {
            Enabled = true,
            EmbeddingUrl = "ftp://invalid",
            QdrantUrl = "",
            CollectionName = "bad name!",
        }).Failed.Should().BeTrue();
    }

    private static HttpResponseMessage OkJson(object payload) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class FailingEmbeddingClient : ITourEmbeddingClient
    {
        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Embedding service offline");

        public Task<IReadOnlyList<float[]>> EmbedPassagesAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Embedding service offline");
    }
}