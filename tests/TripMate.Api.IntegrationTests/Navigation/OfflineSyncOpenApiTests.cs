using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

using Swashbuckle.AspNetCore.Swagger;

using TripMate.Api.IntegrationTests.Infrastructure;

namespace TripMate.Api.IntegrationTests.Navigation;

[Collection(nameof(TripMateApiFactory))]
public sealed class OfflineSyncOpenApiTests
{
    private const string SubmitPath = "/api/v1/navigation-sessions/{sessionId}/offline-sync";
    private const string ConflictsPath = "/api/v1/navigation-sessions/{sessionId}/offline-sync/conflicts";
    private const string AckPath = "/api/v1/navigation-sessions/{sessionId}/offline-sync/conflicts/{conflictId}/acknowledgement";

    [Fact]
    public async Task SubmitDocumentsTheBodyAndEveryRequestLevelFailure()
    {
        using var openApi = await LoadAsync();
        var post = openApi.RootElement.GetProperty("paths").GetProperty(SubmitPath).GetProperty("post");

        post.GetProperty("requestBody").GetProperty("required").GetBoolean().Should().BeTrue();
        SchemaName(post.GetProperty("requestBody")).Should().Be("OfflineSyncRequest");
        var responses = post.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "409", "500" })
        {
            responses.TryGetProperty(status, out _).Should().BeTrue($"POST offline-sync documents {status}");
        }
    }

    [Fact]
    public async Task ConflictEndpointsDocumentTheListAndTheNoContentAcknowledgement()
    {
        using var openApi = await LoadAsync();
        var paths = openApi.RootElement.GetProperty("paths");

        var list = paths.GetProperty(ConflictsPath).GetProperty("get");
        list.GetProperty("parameters").EnumerateArray()
            .Should().Contain(parameter => parameter.GetProperty("name").GetString() == "includeAcknowledged");
        list.GetProperty("responses").TryGetProperty("200", out _).Should().BeTrue();

        var ack = paths.GetProperty(AckPath).GetProperty("put");
        var responses = ack.GetProperty("responses");
        responses.TryGetProperty("204", out _).Should().BeTrue();
        responses.TryGetProperty("403", out _).Should().BeTrue();
        responses.TryGetProperty("404", out _).Should().BeTrue();
        responses.TryGetProperty("200", out _).Should().BeFalse("the acknowledgement returns 204 like AcknowledgeAlert");
    }

    [Fact]
    public async Task RequestAndResponseSchemasExposeTheContractFields()
    {
        using var openApi = await LoadAsync();
        var schemas = openApi.RootElement.GetProperty("components").GetProperty("schemas");

        var request = schemas.GetProperty("OfflineSyncRequest").GetProperty("properties");
        request.TryGetProperty("batchId", out _).Should().BeTrue();
        request.TryGetProperty("deviceId", out _).Should().BeTrue();
        request.TryGetProperty("records", out _).Should().BeTrue();

        var record = schemas.GetProperty("OfflineSyncRecordRequest").GetProperty("properties");
        foreach (var name in new[] { "clientRecordId", "type", "capturedAtUtc", "localVersion", "itemId", "latitude", "longitude" })
        {
            record.TryGetProperty(name, out _).Should().BeTrue($"the record schema has {name}");
        }

        var result = schemas.GetProperty("OfflineSyncRecordResult").GetProperty("properties");
        foreach (var name in new[] { "index", "clientRecordId", "type", "outcome", "reasonCode", "conflict" })
        {
            result.TryGetProperty(name, out _).Should().BeTrue($"the result schema has {name}");
        }

        schemas.GetProperty("OfflineSyncSummary").GetProperty("properties").EnumerateObject()
            .Select(property => property.Name)
            .Should().BeEquivalentTo("total", "applied", "replayed", "conflicts", "rejected");
    }

    private static string? SchemaName(JsonElement requestBody) =>
        requestBody.GetProperty("content").GetProperty("application/json").GetProperty("schema")
            .GetProperty("$ref").GetString()?.Split('/').Last();

    private static async Task<JsonDocument> LoadAsync()
    {
        await using var factory = new TripMateApiFactory();
        var swaggerProvider = factory.Services.GetRequiredService<ISwaggerProvider>();
        var json = await swaggerProvider.GetSwagger("v1").SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_0);
        return JsonDocument.Parse(json);
    }
}