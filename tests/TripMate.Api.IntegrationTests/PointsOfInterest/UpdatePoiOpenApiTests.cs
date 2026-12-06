using System.Text.Json;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

using Swashbuckle.AspNetCore.Swagger;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public sealed class UpdatePoiOpenApiTests
{
    private const string AdminPoiPath = "/api/v1/admin/pois/{id}";

    [Fact]
    public async Task AdminPoiPath_DocumentsGetAndPutResponses()
    {
        using var openApi = await LoadOpenApiAsync();
        var path = openApi.RootElement.GetProperty("paths").GetProperty(AdminPoiPath);

        var get = path.GetProperty("get").GetProperty("responses");
        get.EnumerateObject().Select(response => response.Name).Should().Contain(["200", "401", "403", "404"]);
        AssertResponseSchema(get.GetProperty("200"), "AdminPoiDetailDto");

        var put = path.GetProperty("put").GetProperty("responses");
        put.EnumerateObject().Select(response => response.Name).Should().Contain(
            ["200", "400", "401", "403", "404", "409", "503"]);
        AssertResponseSchema(put.GetProperty("200"), "UpdatePoiResultDto");
    }

    [Fact]
    public async Task AdminPoiWithPhotosPath_DocumentsMultipartContract()
    {
        using var openApi = await LoadOpenApiAsync();
        var path = openApi.RootElement.GetProperty("paths")
            .GetProperty("/api/v1/admin/pois/{id}/with-photos");
        var put = path.GetProperty("put");
        var requestBody = put.GetProperty("requestBody");
        requestBody.TryGetProperty("content", out var content).Should().BeTrue(requestBody.GetRawText());
        content.TryGetProperty("multipart/form-data", out var multipart).Should().BeTrue(content.GetRawText());
        var multipartSchema = multipart.GetProperty("schema");
        if (multipartSchema.TryGetProperty("$ref", out var requestReference))
        {
            requestReference.GetString().Should().Contain("PutWithPhotos");
        }
        else
        {
            multipartSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name)
                .Should().Contain(["poi", "photos"]);
        }
        put.GetProperty("responses").EnumerateObject().Select(response => response.Name)
            .Should().Contain(["200", "400", "401", "403", "404", "409", "503"]);
        AssertResponseSchema(put.GetProperty("responses").GetProperty("200"), "UpdatePoiResultDto");
    }

    [Fact]
    public async Task UpdatePoiCommand_RequiresFullReplaceFieldsAndOmitsIdentityAndStatus()
    {
        using var openApi = await LoadOpenApiAsync();
        var request = Schemas(openApi).GetProperty("UpdatePoiCommand");
        var properties = request.GetProperty("properties");

        RequiredPropertyNames(request).Should().BeEquivalentTo(
            [
                "name",
                "categoryId",
                "latitude",
                "longitude",
                "indoorOutdoor",
                "averageVisitDurationMinutes",
                "hasShelter",
                "openingHours",
                "tagIds",
                "expectedUpdatedAtUtc",
            ]);
        properties.EnumerateObject().Select(property => property.Name)
            .Should().NotContain(["status", "id", "poiId"]);
        properties.EnumerateObject().Select(property => property.Name)
            .Should().Contain(["address", "description", "confirmDuplicate", "referenceSnapshotToken", "retainedPhotoIds"]);
        properties.GetProperty("retainedPhotoIds").GetProperty("items").GetProperty("type").GetString()
            .Should().Be("integer");
    }

    [Fact]
    public async Task UpdatePoiCommand_DocumentsFieldConstraints()
    {
        using var openApi = await LoadOpenApiAsync();
        var schemas = Schemas(openApi);
        var properties = schemas.GetProperty("UpdatePoiCommand").GetProperty("properties");

        var name = properties.GetProperty("name");
        name.GetProperty("minLength").GetInt32().Should().Be(1);
        name.GetProperty("maxLength").GetInt32().Should().Be(PointOfInterest.NameMaxLength);
        IsNullable(name).Should().BeFalse();
        properties.GetProperty("address").GetProperty("maxLength").GetInt32()
            .Should().Be(PointOfInterest.AddressMaxLength);
        properties.GetProperty("description").GetProperty("maxLength").GetInt32()
            .Should().Be(PointOfInterest.DescriptionMaxLength);
        AssertRange(properties.GetProperty("latitude"), -90, 90);
        AssertRange(properties.GetProperty("longitude"), -180, 180);
        IsNullable(properties.GetProperty("latitude")).Should().BeFalse();
        IsNullable(properties.GetProperty("longitude")).Should().BeFalse();
        properties.GetProperty("categoryId").GetProperty("minimum").GetDecimal().Should().Be(1);
        properties.GetProperty("averageVisitDurationMinutes").GetProperty("minimum").GetDecimal().Should().Be(1);
        IsNullable(properties.GetProperty("averageVisitDurationMinutes")).Should().BeFalse();
        IsNullable(properties.GetProperty("hasShelter")).Should().BeFalse();

        var tagIds = properties.GetProperty("tagIds");
        tagIds.GetProperty("items").GetProperty("type").GetString().Should().Be("integer");
        tagIds.GetProperty("items").GetProperty("minimum").GetDecimal().Should().Be(1);
        IsNullable(tagIds).Should().BeFalse();

        var openingHours = properties.GetProperty("openingHours");
        openingHours.GetProperty("items").GetProperty("$ref").GetString()
            .Should().Be("#/components/schemas/CreatePoiOpeningHourInput");
        IsNullable(openingHours).Should().BeFalse();
        var dayOfWeek = schemas.GetProperty("CreatePoiOpeningHourInput")
            .GetProperty("properties").GetProperty("dayOfWeek");
        dayOfWeek.GetProperty("type").GetString().Should().Be("integer");
        AssertRange(dayOfWeek, 0, 6);

        var indoorOutdoor = properties.GetProperty("indoorOutdoor");
        indoorOutdoor.GetProperty("type").GetString().Should().Be("string");
        indoorOutdoor.GetProperty("enum").EnumerateArray().Select(value => value.GetString())
            .Should().Equal(Enum.GetNames<IndoorOutdoorType>());
        IsNullable(indoorOutdoor).Should().BeFalse();

        var expectedUpdatedAt = properties.GetProperty("expectedUpdatedAtUtc");
        expectedUpdatedAt.GetProperty("type").GetString().Should().Be("string");
        expectedUpdatedAt.GetProperty("format").GetString().Should().Be("date-time");
        IsNullable(expectedUpdatedAt).Should().BeFalse();
    }

    [Fact]
    public async Task AdminPoiDetailDto_DocumentsStringEnumsAndNestedObjects()
    {
        using var openApi = await LoadOpenApiAsync();
        var schemas = Schemas(openApi);
        var detail = schemas.GetProperty("AdminPoiDetailDto");
        var properties = detail.GetProperty("properties");

        RequiredPropertyNames(detail).Should().BeEquivalentTo(
            properties.EnumerateObject().Select(property => property.Name));
        AssertEnumProperty(schemas, properties.GetProperty("indoorOutdoor"), Enum.GetNames<IndoorOutdoorType>());
        AssertEnumProperty(schemas, properties.GetProperty("status"), Enum.GetNames<PointOfInterestStatus>());
        IsNullable(properties.GetProperty("name")).Should().BeFalse();
        IsNullable(properties.GetProperty("categoryName")).Should().BeFalse();
        IsNullable(properties.GetProperty("openingHours")).Should().BeFalse();
        IsNullable(properties.GetProperty("tagIds")).Should().BeFalse();
        IsNullable(properties.GetProperty("photos")).Should().BeFalse();
        properties.GetProperty("photos").GetProperty("items").GetProperty("$ref").GetString()
            .Should().Be("#/components/schemas/PoiPhotoDto");
        IsNullable(properties.GetProperty("description")).Should().BeTrue();
        IsNullable(properties.GetProperty("address")).Should().BeTrue();

        AssertReference(properties.GetProperty("commercialLinks"), "AdminPoiCommercialLinksDto");
        AssertReference(properties.GetProperty("references"), "AdminPoiReferencesDto");

        var commercialLinks = schemas.GetProperty("AdminPoiCommercialLinksDto");
        RequiredPropertyNames(commercialLinks).Should().BeEquivalentTo(
            ["hasProviderLink", "commercialServiceCount"]);
        var references = schemas.GetProperty("AdminPoiReferencesDto");
        RequiredPropertyNames(references).Should().BeEquivalentTo(
            [
                "activeItinerariesCount",
                "activeRoutesCount",
                "openCommercialBookingsCount",
                "hasActiveReferences",
                "referenceSnapshotToken",
            ]);
        IsNullable(references.GetProperty("properties").GetProperty("referenceSnapshotToken")).Should().BeFalse();

        var openingHour = schemas.GetProperty("PoiOpeningHourDto").GetProperty("properties");
        openingHour.GetProperty("dayOfWeek").GetProperty("type").GetString().Should().Be("integer");
        openingHour.GetProperty("dayOfWeek").TryGetProperty("enum", out _).Should().BeFalse();
    }

    [Fact]
    public async Task UpdatePoiResultDto_DocumentsRequiredResultFields()
    {
        using var openApi = await LoadOpenApiAsync();
        var result = Schemas(openApi).GetProperty("UpdatePoiResultDto");
        var properties = result.GetProperty("properties");

        RequiredPropertyNames(result).Should().BeEquivalentTo(
            ["messageCode", "message", "changedFields", "poi"]);
        IsNullable(properties.GetProperty("messageCode")).Should().BeFalse();
        IsNullable(properties.GetProperty("message")).Should().BeFalse();
        IsNullable(properties.GetProperty("changedFields")).Should().BeFalse();
        properties.GetProperty("changedFields").GetProperty("items").GetProperty("type").GetString()
            .Should().Be("string");
        AssertReference(properties.GetProperty("poi"), "AdminPoiDetailDto");
    }

    private static async Task<JsonDocument> LoadOpenApiAsync()
    {
        await using var factory = new TripMateApiFactory();
        var document = factory.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
        return JsonDocument.Parse(await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_0));
    }

    private static JsonElement Schemas(JsonDocument openApi) =>
        openApi.RootElement.GetProperty("components").GetProperty("schemas");

    private static void AssertResponseSchema(JsonElement response, string expectedSchema)
    {
        var references = response.GetProperty("content")
            .EnumerateObject()
            .Select(mediaType => mediaType.Value.GetProperty("schema").GetProperty("$ref").GetString())
            .ToArray();

        references.Should().NotBeEmpty();
        references.Should().OnlyContain(reference => reference == $"#/components/schemas/{expectedSchema}");
    }

    private static void AssertReference(JsonElement property, string expectedSchema)
    {
        var reference = property.TryGetProperty("$ref", out var direct)
            ? direct.GetString()
            : property.GetProperty("allOf")[0].GetProperty("$ref").GetString();
        reference.Should().Be($"#/components/schemas/{expectedSchema}");
    }

    private static void AssertEnumProperty(JsonElement schemas, JsonElement property, string[] expectedNames)
    {
        // A non-nullable enum property is a $ref to its component schema (PoiEnumSchemaFilter).
        if (property.TryGetProperty("$ref", out var reference))
        {
            property = schemas.GetProperty(reference.GetString()!.Split('/')[^1]);
        }

        property.GetProperty("type").GetString().Should().Be("string");
        property.GetProperty("enum").EnumerateArray().Select(value => value.GetString())
            .Should().Equal(expectedNames);
        IsNullable(property).Should().BeFalse();
    }

    private static string[] RequiredPropertyNames(JsonElement schema) =>
        schema.GetProperty("required")
            .EnumerateArray()
            .Select(property => property.GetString()!)
            .ToArray();

    private static void AssertRange(JsonElement property, decimal minimum, decimal maximum)
    {
        property.GetProperty("minimum").GetDecimal().Should().Be(minimum);
        property.GetProperty("maximum").GetDecimal().Should().Be(maximum);
    }

    private static bool IsNullable(JsonElement property) =>
        property.TryGetProperty("nullable", out var nullable) && nullable.GetBoolean();
}
