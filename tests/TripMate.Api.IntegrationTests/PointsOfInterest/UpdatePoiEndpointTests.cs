using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SkiaSharp;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Media;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

using DomainServiceProvider = TripMate.Domain.Entities.ServiceProvider;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

/// <summary>
/// Contract tests for PUT /api/v1/admin/pois/{id} (UC-52): the error table of the spec (section 5.2),
/// the optimistic-concurrency precision rule and the audit/no-op behaviour. Every rejection also proves
/// that nothing was stored (POI row, opening hours, tags and audit count are unchanged).
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public class UpdatePoiEndpointTests
{
    private const string BaseRoute = "/api/v1/admin/pois";
    private const string ProblemJson = "application/problem+json";

    // Sub-millisecond ticks on purpose: UpdatedAtUtc serializes as .1234567, so truncating the string
    // to three digits (what a JavaScript Date round trip does) really changes the instant.
    private static readonly DateTimeOffset PreciseSeedTime =
        new DateTimeOffset(2026, 11, 20, 9, 15, 30, TimeSpan.Zero).AddTicks(1234567);

    private static readonly DateTimeOffset SeedTime = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PutWithPhotos_BindsPhotoFileAndRetainedIdsInsidePoiJson()
    {
        var storage = new TestPoiPhotoStorage();
        await using var factory = new TripMateApiFactory(configureTestServices: services =>
        {
            services.RemoveAll<IPoiPhotoStorage>();
            services.AddSingleton<IPoiPhotoStorage>(storage);
        });
        var seed = await SeedAsync(factory);
        var oldPhotoId = await SeedPhotoAsync(factory, seed.PoiId, "https://example.com/keep.png");
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var poi = await ReadEditBodyAsync(client, seed.PoiId);
        poi["retainedPhotoIds"] = new[] { oldPhotoId };
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(poi)), "poi");
        using var bitmap = new SKBitmap(2, 2);
        bitmap.Erase(SKColors.CadetBlue);
        using var image = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var file = new ByteArrayContent(image.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "photos", "replacement.png");

        var response = await client.PutAsync($"{BaseRoute}/{seed.PoiId}/with-photos", form);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var responseJson = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        responseJson.RootElement.GetProperty("changedFields").EnumerateArray()
            .Select(item => item.GetString()).Should().Contain("photos");
        var detailPhotos = responseJson.RootElement.GetProperty("poi").GetProperty("photos");
        detailPhotos.GetArrayLength().Should().Be(2);
        detailPhotos[0].GetProperty("url").GetString().Should().Be("https://example.com/keep.png");
        detailPhotos[1].GetProperty("url").GetString().Should().Be("https://example.com/updated.png");
        storage.Uploads.Should().HaveCount(1);
        (await factory.WithDbContextAsync(context => context.PoiPhotos.CountAsync(photo => photo.PointOfInterestId == seed.PoiId)))
            .Should().Be(2);
    }

    [Fact]
    public async Task PutWithPhotos_AllPhotosRemovedWithoutFilePartsIsAccepted()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        await SeedPhotoAsync(factory, seed.PoiId, "https://example.com/remove.png");
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var poi = await ReadEditBodyAsync(client, seed.PoiId);
        poi["retainedPhotoIds"] = Array.Empty<long>();
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(poi)), "poi");

        var response = await client.PutAsync($"{BaseRoute}/{seed.PoiId}/with-photos", form);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await factory.WithDbContextAsync(context => context.PoiPhotos.CountAsync(photo => photo.PointOfInterestId == seed.PoiId)))
            .Should().Be(0);
    }

    // ---------------------------------------------------------------- 400 validation

    [Theory]
    [InlineData("emptyName", "name")]
    [InlineData("latitudeAboveRange", "latitude")]
    [InlineData("latitudeBelowRange", "latitude")]
    [InlineData("longitudeAboveRange", "longitude")]
    [InlineData("longitudeBelowRange", "longitude")]
    [InlineData("nullOpeningHours", "openingHours")]
    [InlineData("nullTagIds", "tagIds")]
    [InlineData("missingExpectedUpdatedAtUtc", "expectedUpdatedAtUtc")]
    public async Task Put_InvalidBody_Returns400AndStoresNothing(string scenario, string expectedErrorKey)
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);
        before.Hours.Should().NotBeEmpty("a vacuous seed would not prove that nothing is cleared");
        before.Tags.Should().NotBeEmpty();

        switch (scenario)
        {
            case "emptyName": body["name"] = "   "; break;
            case "latitudeAboveRange": body["latitude"] = 90.000001m; break;
            case "latitudeBelowRange": body["latitude"] = -90.000001m; break;
            case "longitudeAboveRange": body["longitude"] = 180.000001m; break;
            case "longitudeBelowRange": body["longitude"] = -180.000001m; break;
            case "nullOpeningHours": body["openingHours"] = null; break;
            case "nullTagIds": body["tagIds"] = null; break;
            case "missingExpectedUpdatedAtUtc": body.Remove("expectedUpdatedAtUtc"); break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest, errorCode: null);
        problem.TryGetProperty("errors", out var errors).Should().BeTrue();
        errors.EnumerateObject().Select(property => property.Name)
            .Should().Contain(
                name => string.Equals(name, expectedErrorKey, StringComparison.OrdinalIgnoreCase),
                $"the error for '{expectedErrorKey}' must be reported");
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);
    }

    [Fact]
    public async Task Put_DayOfWeekAsNonNumericString_Returns400AndStoresNothing()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);
        body["openingHours"] = new object[]
        {
            new { dayOfWeek = "Monday", openTime = "08:00:00", closeTime = "18:00:00", isClosed = false },
        };

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        await ReadProblemAsync(response, HttpStatusCode.BadRequest, errorCode: null);
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);
    }

    [Fact]
    public async Task Put_QuotedDigitDayOfWeek_IsAcceptedLikeCreate()
    {
        // Pins the current behaviour of the global JSON options (numbers may be read from quoted digits),
        // exactly as in Create POI. If this starts failing, the JSON options changed: re-check the wire
        // format promised to clients before touching the test.
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        body["openingHours"] = new object[]
        {
            new { dayOfWeek = "3", openTime = "09:00:00", closeTime = "17:00:00", isClosed = false },
        };

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var stored = await CaptureAsync(factory, seed.PoiId);
        stored.Hours.Should().Equal("3|09:00:00|17:00:00|False");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("omitted")]
    public async Task Put_NullListsAreRejectedNotCleared(string form)
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);
        before.Hours.Should().HaveCount(2);
        before.Tags.Should().HaveCount(1);

        if (form == "null")
        {
            body["openingHours"] = null;
            body["tagIds"] = null;
        }
        else
        {
            body.Remove("openingHours");
            body.Remove("tagIds");
        }

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest, errorCode: null);
        var keys = problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToList();
        keys.Should().Contain(name => string.Equals(name, "openingHours", StringComparison.OrdinalIgnoreCase));
        keys.Should().Contain(name => string.Equals(name, "tagIds", StringComparison.OrdinalIgnoreCase));
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before, "hours and tags must not be wiped");
    }

    // ---------------------------------------------------------------- 404

    [Fact]
    public async Task Put_UnknownPoi_Returns404NotFound()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId + 1000}", body);

        await ReadProblemAsync(response, HttpStatusCode.NotFound, "Poi.NotFound");
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);
    }

    [Fact]
    public async Task Put_UnknownCategory_Returns404ReferenceNotFound()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);
        body["categoryId"] = seed.CategoryId + 9999;

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        await ReadProblemAsync(response, HttpStatusCode.NotFound, "Poi.ReferenceNotFound");
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);
    }

    [Fact]
    public async Task Put_UnknownTag_Returns404ReferenceNotFound()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);
        body["tagIds"] = new[] { seed.TagId, seed.OtherTagId + 9999 };

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        await ReadProblemAsync(response, HttpStatusCode.NotFound, "Poi.ReferenceNotFound");
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);
    }

    // ---------------------------------------------------------------- 409

    [Fact]
    public async Task Put_InactivePoi_Returns409Inactive()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, inactive: true);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);

        // GET serves an Inactive POI normally (D3), so the edit body can be built from it.
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);
        before.Poi.Should().Contain("Inactive");
        body["name"] = "Renamed while inactive";

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        await ReadProblemAsync(response, HttpStatusCode.Conflict, "Poi.Inactive");
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);
    }

    [Fact]
    public async Task Put_StaleExpectedUpdatedAt_Returns409StaleVersion()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var staleBody = await ReadEditBodyAsync(client, seed.PoiId);

        // A second editor saves first.
        var otherEditorBody = await ReadEditBodyAsync(client, seed.PoiId);
        otherEditorBody["name"] = "Saved by the other editor";
        (await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", otherEditorBody))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var before = await CaptureAsync(factory, seed.PoiId);
        before.Poi.Should().Contain("Saved by the other editor");

        staleBody["name"] = "Saved by me, from an old screen";
        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", staleBody);

        await ReadProblemAsync(response, HttpStatusCode.Conflict, "Poi.StaleVersion");
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);
    }

    [Fact]
    public async Task Put_CategoryChangeOnPoiWithCommercialData_Returns409CategoryChangeBlocked()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        await SeedProviderLinkAsync(factory, seed.PoiId, serviceCount: 2);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);
        body["categoryId"] = seed.OtherCategoryId;

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        var problem = await ReadProblemAsync(response, HttpStatusCode.Conflict, "Poi.CategoryChangeBlocked");
        problem.GetProperty("hasProviderLink").GetBoolean().Should().BeTrue();
        problem.GetProperty("commercialServiceCount").GetInt32().Should().Be(2);
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);
    }

    [Fact]
    public async Task Put_UnchangedCategoryOnPoiWithCommercialData_Succeeds()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        await SeedProviderLinkAsync(factory, seed.PoiId, serviceCount: 1);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        body["name"] = "Renamed with commercial data attached";

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await CaptureAsync(factory, seed.PoiId)).Poi.Should().Contain("Renamed with commercial data attached");
    }

    [Fact]
    public async Task Put_NameAndLocationOfAnotherActivePoi_Returns409PossibleDuplicateThen200WhenConfirmed()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        var existingId = await SeedOtherPoiAsync(factory, seed, "Cham Museum");
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);
        body["name"] = "  cham MUSEUM  ";

        var rejected = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        var problem = await ReadProblemAsync(rejected, HttpStatusCode.Conflict, "Poi.PossibleDuplicate");
        problem.GetProperty("existingPoiId").GetInt64().Should().Be(existingId);
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);

        body["confirmDuplicate"] = true;
        var confirmed = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        (await CaptureAsync(factory, seed.PoiId)).Poi.Should().Contain("cham MUSEUM");
    }

    [Fact]
    public async Task Put_PlanningChangeOnReferencedPoi_Returns409ReferenceMismatchThen200WithReturnedToken()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        await SeedReferencesAsync(factory, seed);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var before = await CaptureAsync(factory, seed.PoiId);
        body["latitude"] = 16.070000m;

        var rejected = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        var problem = await ReadProblemAsync(rejected, HttpStatusCode.Conflict, "POI.ReferenceMismatch");
        problem.GetProperty("messageCode").GetString().Should().Be("MSG194");
        problem.GetProperty("activeItinerariesCount").GetInt32().Should().Be(1);
        problem.GetProperty("activeRoutesCount").GetInt32().Should().Be(1);
        problem.GetProperty("openCommercialBookingsCount").GetInt32().Should().Be(1);
        var token = problem.GetProperty("referenceSnapshotToken").GetString();
        token.Should().NotBeNullOrWhiteSpace();
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);

        body["referenceSnapshotToken"] = token;
        var confirmed = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        var audit = await LoadAuditRowsAsync(factory, seed.PoiId);
        audit.Should().ContainSingle();
        using var afterData = JsonDocument.Parse(audit[0].AfterData!);
        var acknowledged = afterData.RootElement.GetProperty("acknowledgedReferences");
        acknowledged.GetProperty("activeItinerariesCount").GetInt32().Should().Be(1);
        acknowledged.GetProperty("referenceSnapshotToken").GetString().Should().Be(token);
    }

    [Fact]
    public async Task Put_NonPlanningChangeOnReferencedPoi_NeedsNoToken()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        await SeedReferencesAsync(factory, seed);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        body["description"] = "Only the description changed.";

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    // ---------------------------------------------------------------- updatedAtUtc precision (Review Focus 3)

    [Fact]
    public async Task Put_EchoingUpdatedAtVerbatim_Succeeds()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var updatedAt = (string)body["expectedUpdatedAtUtc"]!;
        updatedAt.Should().MatchRegex(SevenFractionalDigits, "the seed must carry sub-millisecond ticks");
        body["name"] = "Verbatim echo";

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await CaptureAsync(factory, seed.PoiId)).Poi.Should().Contain("Verbatim echo");
    }

    [Fact]
    public async Task Put_UpdatedAtTruncatedToMilliseconds_Returns409StaleVersion()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var verbatim = (string)body["expectedUpdatedAtUtc"]!;

        // Prove the test is not vacuous: 7 fractional digits, and 3 digits is a different instant.
        verbatim.Should().MatchRegex(SevenFractionalDigits);
        var truncated = DateTimeOffset.Parse(verbatim, CultureInfo.InvariantCulture)
            .UtcDateTime
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        truncated.Should().MatchRegex(@"\.\d{3}Z$");
        DateTimeOffset.Parse(truncated, CultureInfo.InvariantCulture)
            .Should().NotBe(DateTimeOffset.Parse(verbatim, CultureInfo.InvariantCulture));

        var before = await CaptureAsync(factory, seed.PoiId);
        body["name"] = "Millisecond round trip";
        body["expectedUpdatedAtUtc"] = truncated;

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        await ReadProblemAsync(response, HttpStatusCode.Conflict, "Poi.StaleVersion");
        (await CaptureAsync(factory, seed.PoiId)).Should().Be(before);

        // The same request with the verbatim string succeeds.
        body["expectedUpdatedAtUtc"] = verbatim;
        var accepted = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Put_UpdatedAtWithEquivalentOffsetSpelling_Succeeds()
    {
        // Spec 5.2: the comparison is on the instant, so "Z" instead of "+00:00" is the same version.
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var verbatim = (string)body["expectedUpdatedAtUtc"]!;
        verbatim.Should().EndWith("+00:00");
        body["expectedUpdatedAtUtc"] = verbatim[..^"+00:00".Length] + "Z";
        body["name"] = "Equivalent spelling";

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    // ---------------------------------------------------------------- success paths

    [Fact]
    public async Task Put_ThenGet_ReflectsNewValuesAndNewUpdatedAt()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var oldUpdatedAt = (string)body["expectedUpdatedAtUtc"]!;
        body["name"] = "  Han Market (renamed)  ";
        body["categoryId"] = seed.OtherCategoryId;
        body["latitude"] = 16.0678m;
        body["longitude"] = 108.2208m;
        body["address"] = "119 Tran Phu";
        body["description"] = "Central market.";
        body["indoorOutdoor"] = "Indoor";
        body["averageVisitDurationMinutes"] = 45;
        body["hasShelter"] = true;
        body["openingHours"] = new object[]
        {
            new { dayOfWeek = 0, openTime = "06:00:00", closeTime = "19:00:00", isClosed = false },
            new { dayOfWeek = 6, openTime = (string?)null, closeTime = (string?)null, isClosed = true },
        };
        body["tagIds"] = new[] { seed.OtherTagId };

        var put = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        using var putBody = JsonDocument.Parse(await put.Content.ReadAsStringAsync());
        putBody.RootElement.GetProperty("messageCode").GetString().Should().Be("MSG192");
        putBody.RootElement.GetProperty("changedFields").EnumerateArray()
            .Select(item => item.GetString())
            .Should().BeEquivalentTo(
            [
                "name", "categoryId", "latitude", "longitude", "address", "description",
                "indoorOutdoor", "averageVisitDurationMinutes", "hasShelter", "openingHours", "tagIds",
            ]);
        var newUpdatedAt = putBody.RootElement.GetProperty("poi").GetProperty("updatedAtUtc").GetString();
        newUpdatedAt.Should().NotBe(oldUpdatedAt);

        var get = await client.GetAsync($"{BaseRoute}/{seed.PoiId}");
        get.StatusCode.Should().Be(HttpStatusCode.OK);
        using var getBody = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
        var poi = getBody.RootElement;
        poi.GetProperty("name").GetString().Should().Be("Han Market (renamed)");
        poi.GetProperty("categoryId").GetInt32().Should().Be(seed.OtherCategoryId);
        poi.GetProperty("latitude").GetDecimal().Should().Be(16.0678m);
        poi.GetProperty("longitude").GetDecimal().Should().Be(108.2208m);
        poi.GetProperty("address").GetString().Should().Be("119 Tran Phu");
        poi.GetProperty("description").GetString().Should().Be("Central market.");
        poi.GetProperty("indoorOutdoor").GetString().Should().Be("Indoor");
        poi.GetProperty("averageVisitDurationMinutes").GetInt32().Should().Be(45);
        poi.GetProperty("hasShelter").GetBoolean().Should().BeTrue();
        poi.GetProperty("status").GetString().Should().Be("Active");
        poi.GetProperty("tagIds").EnumerateArray().Select(item => item.GetInt32())
            .Should().Equal(seed.OtherTagId);
        var hours = poi.GetProperty("openingHours").EnumerateArray().ToList();
        hours.Select(hour => hour.GetProperty("dayOfWeek").GetInt32()).Should().Equal(0, 6);
        hours[0].GetProperty("openTime").GetString().Should().Be("06:00:00");
        hours[1].GetProperty("isClosed").GetBoolean().Should().BeTrue();
        poi.GetProperty("updatedAtUtc").GetString().Should().Be(newUpdatedAt).And.NotBe(oldUpdatedAt);
    }

    [Fact]
    public async Task Put_ThenPublicGet_ReflectsNewValues()
    {
        // AC2: the traveller-facing read model shows the edit straight away, no cache in between.
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var staff = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        using var anonymous = factory.CreateClient();
        var body = await ReadEditBodyAsync(staff, seed.PoiId);
        body["name"] = "  Han Market (renamed)  ";
        body["categoryId"] = seed.OtherCategoryId;
        body["latitude"] = 16.0678m;
        body["longitude"] = 108.2208m;
        body["openingHours"] = new object[]
        {
            new { dayOfWeek = 0, openTime = "06:00:00", closeTime = "19:00:00", isClosed = false },
            new { dayOfWeek = 6, openTime = (string?)null, closeTime = (string?)null, isClosed = true },
        };
        body["tagIds"] = new[] { seed.OtherTagId };

        var put = await staff.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        using var putBody = JsonDocument.Parse(await put.Content.ReadAsStringAsync());
        var newUpdatedAt = putBody.RootElement.GetProperty("poi").GetProperty("updatedAtUtc").GetString();

        var get = await anonymous.GetAsync($"/api/v1/pois/{seed.PoiId}");

        get.StatusCode.Should().Be(HttpStatusCode.OK, await get.Content.ReadAsStringAsync());
        using var publicBody = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
        var poi = publicBody.RootElement;
        poi.GetProperty("id").GetInt64().Should().Be(seed.PoiId);
        poi.GetProperty("name").GetString().Should().Be("Han Market (renamed)");
        poi.GetProperty("status").GetString().Should().Be("Active");
        poi.GetProperty("categoryId").GetInt32().Should().Be(seed.OtherCategoryId);
        poi.GetProperty("categoryName").GetString().Should().Be("Market");
        poi.GetProperty("latitude").GetDecimal().Should().Be(16.0678m);
        poi.GetProperty("longitude").GetDecimal().Should().Be(108.2208m);
        var hours = poi.GetProperty("openingHours").EnumerateArray().ToList();
        hours.Select(hour => hour.GetProperty("dayOfWeek").GetInt32()).Should().Equal(0, 6);
        hours[0].GetProperty("openTime").GetString().Should().Be("06:00:00");
        hours[0].GetProperty("closeTime").GetString().Should().Be("19:00:00");
        hours[1].GetProperty("isClosed").GetBoolean().Should().BeTrue();
        var tags = poi.GetProperty("tags").EnumerateArray().ToList();
        tags.Select(tag => tag.GetProperty("id").GetInt32()).Should().Equal(seed.OtherTagId);
        tags.Select(tag => tag.GetProperty("name").GetString()).Should().Equal("shopping");
        poi.GetProperty("updatedAtUtc").GetString().Should().Be(newUpdatedAt);
    }

    [Fact]
    public async Task Put_NoOp_Returns200WithEmptyChangedFields()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        var originalUpdatedAt = (string)body["expectedUpdatedAtUtc"]!;
        var before = await CaptureAsync(factory, seed.PoiId);

        // Exactly the values GET returned, nothing edited.
        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        result.RootElement.GetProperty("messageCode").GetString().Should().Be("MSG192");
        result.RootElement.GetProperty("changedFields").GetArrayLength().Should().Be(0);
        result.RootElement.GetProperty("poi").GetProperty("updatedAtUtc").GetString()
            .Should().Be(originalUpdatedAt, "a no-op must not bump the version");
        var after = await CaptureAsync(factory, seed.PoiId);
        after.Should().Be(before);
        after.AuditCount.Should().Be(0, "a no-op writes no audit row");
    }

    [Fact]
    public async Task Put_WritesOneAuditRowWithChangedFields()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var body = await ReadEditBodyAsync(client, seed.PoiId);
        body["name"] = "Audited rename";
        body["tagIds"] = new[] { seed.TagId, seed.OtherTagId };

        var response = await client.PutAsJsonAsync($"{BaseRoute}/{seed.PoiId}", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var rows = await LoadAuditRowsAsync(factory, seed.PoiId);
        rows.Should().ContainSingle();
        var row = rows[0];
        row.ActionType.Should().Be(AuditActionTypes.PoiUpdate);
        row.ActorUserId.Should().Be(seed.ActorId);
        row.Result.Should().Be(AuditOutcome.Success);

        using var after = JsonDocument.Parse(row.AfterData!);
        after.RootElement.GetProperty("changedFields").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("name", "tagIds");
        var afterChanges = after.RootElement.GetProperty("changes");
        afterChanges.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo("name", "tagIds");
        afterChanges.GetProperty("name").GetString().Should().Be("Audited rename");
        afterChanges.GetProperty("tagIds").EnumerateArray().Select(item => item.GetInt32())
            .Should().Equal(new[] { seed.TagId, seed.OtherTagId }.Order());
        (!after.RootElement.TryGetProperty("acknowledgedReferences", out var acknowledged)
            || acknowledged.ValueKind == JsonValueKind.Null)
            .Should().BeTrue("no MSG194 confirmation was required");

        using var beforeData = JsonDocument.Parse(row.BeforeData!);
        var beforeChanges = beforeData.RootElement.GetProperty("changes");
        beforeChanges.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo("name", "tagIds");
        beforeChanges.GetProperty("name").GetString().Should().Be("My Khe Beach");
        beforeChanges.GetProperty("tagIds").EnumerateArray().Select(item => item.GetInt32())
            .Should().Equal(seed.TagId);
    }

    // ---------------------------------------------------------------- helpers

    private static string SevenFractionalDigits => @"\.\d{7}[+-]\d{2}:\d{2}$";

    // The edit body is exactly what GET returned for the editable fields (the contract's intended flow);
    // tests then change single members.
    private static async Task<Dictionary<string, object?>> ReadEditBodyAsync(HttpClient client, long poiId)
    {
        var response = await client.GetAsync($"{BaseRoute}/{poiId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        return new Dictionary<string, object?>
        {
            ["name"] = root.GetProperty("name").GetString(),
            ["categoryId"] = root.GetProperty("categoryId").GetInt32(),
            ["latitude"] = root.GetProperty("latitude").Clone(),
            ["longitude"] = root.GetProperty("longitude").Clone(),
            ["address"] = root.GetProperty("address").Clone(),
            ["description"] = root.GetProperty("description").Clone(),
            ["indoorOutdoor"] = root.GetProperty("indoorOutdoor").GetString(),
            ["averageVisitDurationMinutes"] = root.GetProperty("averageVisitDurationMinutes").GetInt32(),
            ["hasShelter"] = root.GetProperty("hasShelter").GetBoolean(),
            ["openingHours"] = root.GetProperty("openingHours").Clone(),
            ["tagIds"] = root.GetProperty("tagIds").Clone(),
            ["expectedUpdatedAtUtc"] = root.GetProperty("updatedAtUtc").GetString(),
            ["confirmDuplicate"] = false,
            ["referenceSnapshotToken"] = null,
        };
    }

    private static async Task<JsonElement> ReadProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string? errorCode)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expectedStatus, text);
        response.Content.Headers.ContentType!.MediaType.Should().Be(ProblemJson, text);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement.Clone();
        if (errorCode is not null)
        {
            root.GetProperty("errorCode").GetString().Should().Be(errorCode, text);
        }

        return root;
    }

    // Everything a rejected request must leave untouched.
    private sealed record StoredState(string Poi, string[] Hours, int[] Tags, int AuditCount)
    {
        public bool Equals(StoredState? other) =>
            other is not null
            && Poi == other.Poi
            && Hours.SequenceEqual(other.Hours)
            && Tags.SequenceEqual(other.Tags)
            && AuditCount == other.AuditCount;

        public override int GetHashCode() => HashCode.Combine(Poi, Hours.Length, Tags.Length, AuditCount);
    }

    private static Task<StoredState> CaptureAsync(TripMateApiFactory factory, long poiId) =>
        factory.WithDbContextAsync(async context =>
        {
            var poi = await context.PointsOfInterest.AsNoTracking().SingleAsync(item => item.Id == poiId);
            var hours = await context.PoiOpeningHours.AsNoTracking()
                .Where(item => item.PointOfInterestId == poiId)
                .OrderBy(item => item.DayOfWeek)
                .ToListAsync();
            var tags = await context.PoiTags.AsNoTracking()
                .Where(item => item.PointOfInterestId == poiId)
                .Select(item => item.TagId)
                .ToListAsync();
            var auditCount = await context.AuditLogs
                .CountAsync(row => row.ActionType == AuditActionTypes.PoiUpdate);

            var poiState = string.Join(
                "|",
                poi.Name,
                poi.CategoryId,
                poi.Latitude.ToString(CultureInfo.InvariantCulture),
                poi.Longitude.ToString(CultureInfo.InvariantCulture),
                poi.Address,
                poi.Description,
                poi.IndoorOutdoor,
                poi.AverageVisitDurationMinutes,
                poi.HasShelter,
                poi.Status,
                poi.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            return new StoredState(
                poiState,
                hours.Select(item =>
                    $"{item.DayOfWeek}|{item.OpenTime:HH:mm:ss}|{item.CloseTime:HH:mm:ss}|{item.IsClosed}").ToArray(),
                tags.Order().ToArray(),
                auditCount);
        });

    private static Task<List<AuditLog>> LoadAuditRowsAsync(TripMateApiFactory factory, long poiId) =>
        factory.WithDbContextAsync(context =>
            context.AuditLogs.AsNoTracking()
                .Where(row => row.ActionType == AuditActionTypes.PoiUpdate && row.AffectedEntityId == poiId)
                .ToListAsync());

    private sealed record SeedResult(
        long ActorId,
        int CategoryId,
        int OtherCategoryId,
        int TagId,
        int OtherTagId,
        long PoiId);

    // POI "My Khe Beach": one opening-hour row for day 1 and a closed row for day 2, one tag. UpdatedAtUtc
    // carries sub-millisecond ticks.
    private static Task<SeedResult> SeedAsync(TripMateApiFactory factory, bool inactive = false) =>
        factory.WithDbContextAsync(async context =>
        {
            var actor = new User
            {
                Email = $"{Guid.NewGuid():N}@example.com",
                FullName = "API Test Actor",
                Role = UserRole.Staff,
                Status = AccountStatus.Active,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime,
            };
            var category = PoiCategory.Create("Attraction", null);
            var otherCategory = PoiCategory.Create("Market", null);
            var tag = Tag.Create("beach");
            var otherTag = Tag.Create("shopping");
            context.Users.Add(actor);
            context.PoiCategories.AddRange(category, otherCategory);
            context.Tags.AddRange(tag, otherTag);
            await context.SaveChangesAsync();

            var poi = PointOfInterest.Create(
                category, "My Khe Beach", 16.061234m, 108.247654m, actor.Id, PreciseSeedTime);
            poi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(8, 0), new TimeOnly(18, 0), false));
            poi.AddOpeningHour(PoiOpeningHour.Create(2, null, null, true));
            poi.AddTag(tag);
            if (inactive)
            {
                poi.TryDeactivate(PreciseSeedTime.AddTicks(7));
            }

            context.PointsOfInterest.Add(poi);
            await context.SaveChangesAsync();

            return new SeedResult(actor.Id, category.Id, otherCategory.Id, tag.Id, otherTag.Id, poi.Id);
        });

    private static Task<long> SeedPhotoAsync(TripMateApiFactory factory, long poiId, string url) =>
        factory.WithDbContextAsync(async context =>
        {
            var poi = await context.PointsOfInterest.SingleAsync(item => item.Id == poiId);
            var photo = PoiPhoto.Create(poi, url);
            context.PoiPhotos.Add(photo);
            await context.SaveChangesAsync();
            return photo.Id;
        });

    private sealed class TestPoiPhotoStorage : IPoiPhotoStorage
    {
        public List<string> Uploads { get; } = [];
        public Task<Uri?> UploadAsync(string publicId, InspectedTourMediaImage image, CancellationToken cancellationToken)
        {
            Uploads.Add(publicId);
            return Task.FromResult<Uri?>(new Uri("https://example.com/updated.png"));
        }
        public Task DeleteAsync(string publicId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // Another Active POI at exactly the same coordinates as the seeded one.
    private static Task<long> SeedOtherPoiAsync(TripMateApiFactory factory, SeedResult seed, string name) =>
        factory.WithDbContextAsync(async context =>
        {
            var category = await context.PoiCategories.SingleAsync(item => item.Id == seed.CategoryId);
            var other = PointOfInterest.Create(
                category, name, 16.061234m, 108.247654m, seed.ActorId, SeedTime);
            context.PointsOfInterest.Add(other);
            await context.SaveChangesAsync();
            return other.Id;
        });

    private static Task SeedProviderLinkAsync(TripMateApiFactory factory, long poiId, int serviceCount) =>
        factory.WithDbContextAsync(async context =>
        {
            var poi = await context.PointsOfInterest.SingleAsync(item => item.Id == poiId);
            var provider = DomainServiceProvider.Create(
                "Linked provider", CommercialService.CategoryHotel, DomainServiceProvider.StatusActive);
            context.ServiceProviders.Add(provider);
            context.ProviderPoiLinks.Add(ProviderPoiLink.Create(provider, poi));
            for (var index = 0; index < serviceCount; index++)
            {
                context.CommercialServices.Add(NewService(provider, poiId, $"Linked service {index}"));
            }

            await context.SaveChangesAsync();
            return true;
        });

    // One Active itinerary visiting the POI, one Active route to another POI, one pending service booking.
    private static Task SeedReferencesAsync(TripMateApiFactory factory, SeedResult seed) =>
        factory.WithDbContextAsync(async context =>
        {
            var poi = await context.PointsOfInterest.Include(item => item.Category)
                .SingleAsync(item => item.Id == seed.PoiId);

            var itinerary = Itinerary.CreateManual(seed.ActorId, "Itinerary 0", Itinerary.ActiveStatus, SeedTime);
            itinerary.AddItem(ItineraryItem.CreateVisit(
                1, poi.Id, SeedTime.AddDays(1), SeedTime.AddDays(1).AddHours(1), false, null, null));
            context.Itineraries.Add(itinerary);

            var target = PointOfInterest.Create(
                poi.Category, "Route target", 16.1m, 108.1m, seed.ActorId, SeedTime);
            context.PointsOfInterest.Add(target);
            await context.SaveChangesAsync();
            context.RouteSegments.Add(RouteSegment.Create(
                poi, target, 5.0m, 15, TransportMode.Car, null, seed.ActorId, Guid.NewGuid(), SeedTime));

            var provider = DomainServiceProvider.Create(
                "Booking provider", CommercialService.CategoryHotel, DomainServiceProvider.StatusActive);
            var service = NewService(provider, poi.Id, "Booked service");
            context.ServiceProviders.Add(provider);
            context.CommercialServices.Add(service);
            await context.SaveChangesAsync();
            context.ServiceBookings.Add(ServiceBooking.CreatePendingRequest(
                seed.ActorId, service.Id, SeedTime.AddDays(2), null, 1, 100000m, SeedTime));

            await context.SaveChangesAsync();
            return true;
        });

    private static CommercialService NewService(DomainServiceProvider provider, long poiId, string name) =>
        CommercialService.Create(
            provider,
            CommercialService.CategoryHotel,
            name,
            500000m,
            CommercialService.PriceUnitPerNight,
            CommercialService.AvailabilityAvailable,
            "VND",
            true,
            null,
            null,
            null,
            SeedTime,
            poiId: poiId);
}
