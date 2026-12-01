using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public class UpdatePoiAuthorizationEndpointTests
{
    private static readonly DateTimeOffset SeedTime =
        new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Put_ActiveStaff_Returns200WithMsg192AndChangedFields()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var expectedUpdatedAtUtc = await GetUpdatedAtUtcAsync(client, seed.PoiId);

        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/pois/{seed.PoiId}",
            ValidBody(seed.CategoryId, "My Khe Beach (renamed)", expectedUpdatedAtUtc));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("messageCode").GetString().Should().Be("MSG192");
        body.RootElement.GetProperty("changedFields").EnumerateArray()
            .Select(item => item.GetString()).Should().BeEquivalentTo(["name"]);
        var poi = body.RootElement.GetProperty("poi");
        poi.GetProperty("id").GetInt64().Should().Be(seed.PoiId);
        poi.GetProperty("name").GetString().Should().Be("My Khe Beach (renamed)");
        poi.GetProperty("updatedAtUtc").GetString().Should().NotBe(expectedUpdatedAtUtc);

        var stored = await LoadPoiAsync(factory, seed.PoiId);
        stored.Name.Should().Be("My Khe Beach (renamed)");
        stored.Status.Should().Be(PointOfInterestStatus.Active);
    }

    [Fact]
    public async Task Put_ActiveAdministrator_Returns200()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, actorRole: UserRole.Administrator);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Administrator);
        var expectedUpdatedAtUtc = await GetUpdatedAtUtcAsync(client, seed.PoiId);

        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/pois/{seed.PoiId}",
            ValidBody(seed.CategoryId, "Admin renamed", expectedUpdatedAtUtc));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await LoadPoiAsync(factory, seed.PoiId)).Name.Should().Be("Admin renamed");
    }

    [Theory]
    [InlineData(UserRole.Traveler)]
    [InlineData(UserRole.TourOperator)]
    public async Task Put_TravelerAndTourOperator_Return403WithAccessRequiredCodeAndNoStore(UserRole role)
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, role);

        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/pois/{seed.PoiId}",
            ValidBody(seed.CategoryId, "Should not be stored", seed.UpdatedAtUtc));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString()
            .Should().Be(ManagedPoiErrors.AccessRequired);
        (await LoadPoiAsync(factory, seed.PoiId)).Name.Should().Be("My Khe Beach");
    }

    [Fact]
    public async Task Put_NoToken_Returns401()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/pois/{seed.PoiId}",
            ValidBody(seed.CategoryId, "Should not be stored", seed.UpdatedAtUtc));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
    }

    [Fact]
    public async Task Put_JwtRoleStaffButDbUserLocked_WithValidBody_Returns403()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, actorStatus: AccountStatus.Locked);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);

        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/pois/{seed.PoiId}",
            ValidBody(seed.CategoryId, "Locked actor rename", seed.UpdatedAtUtc));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString()
            .Should().Be(ManagedPoiErrors.AccessRequired);
        (await LoadPoiAsync(factory, seed.PoiId)).Name.Should().Be("My Khe Beach");
    }

    [Fact]
    public async Task Put_NonExistentId_ForTraveler_Returns403NotNotFound()
    {
        // Spec 5.2: the access check runs before the POI lookup, so a caller without permission cannot
        // learn whether an id exists.
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Traveler);

        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/pois/{seed.PoiId + 1000}",
            ValidBody(seed.CategoryId, "Should not be stored", seed.UpdatedAtUtc));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString()
            .Should().Be(ManagedPoiErrors.AccessRequired);
    }

    [Fact]
    public async Task Put_JwtRoleStaffButDbUserLocked_WithInvalidBody_Returns400()
    {
        // Spec 5.2 evaluation order: request validation (400) runs before the handler's DB actor re-check (403).
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, actorStatus: AccountStatus.Locked);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);

        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/pois/{seed.PoiId}",
            ValidBody(seed.CategoryId, "", seed.UpdatedAtUtc));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.TryGetProperty("errors", out _).Should().BeTrue();
    }

    [Theory]
    [InlineData(UserRole.Staff)]
    [InlineData(UserRole.Administrator)]
    public async Task Get_StaffAdministrator_Return200WithNoStore(UserRole role)
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, actorRole: role);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, role);

        var response = await client.GetAsync($"/api/v1/admin/pois/{seed.PoiId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("id").GetInt64().Should().Be(seed.PoiId);
        body.RootElement.GetProperty("status").GetString().Should().Be("Active");
    }

    [Fact]
    public async Task Get_NoToken_Returns401WithNoStore()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/v1/admin/pois/{seed.PoiId}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
    }

    [Theory]
    [InlineData(UserRole.Traveler)]
    [InlineData(UserRole.TourOperator)]
    public async Task Get_TravelerAndTourOperator_Return403WithAccessRequiredCodeAndNoStore(UserRole role)
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, role);

        var response = await client.GetAsync($"/api/v1/admin/pois/{seed.PoiId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString()
            .Should().Be(ManagedPoiErrors.AccessRequired);
    }

    [Fact]
    public async Task Get_JwtStaffButDbUserLocked_Returns403()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory, actorStatus: AccountStatus.Locked);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);

        var response = await client.GetAsync($"/api/v1/admin/pois/{seed.PoiId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString()
            .Should().Be(ManagedPoiErrors.AccessRequired);
    }

    [Fact]
    public async Task Get_NonExistentId_ForTraveler_Returns403NotNotFound()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Traveler);

        var response = await client.GetAsync($"/api/v1/admin/pois/{seed.PoiId + 1000}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (response.Headers.CacheControl?.NoStore).Should().BeTrue();
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString()
            .Should().Be(ManagedPoiErrors.AccessRequired);
    }

    [Fact]
    public async Task Put_RouteIdWinsAndBodyStatusAndIdAreIgnored()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var expectedUpdatedAtUtc = await GetUpdatedAtUtcAsync(client, seed.PoiId);

        var response = await client.PutAsJsonAsync(
            $"/api/v1/admin/pois/{seed.PoiId}",
            new
            {
                id = 999,
                status = "Inactive",
                createdById = 5,
                name = "Route id wins",
                categoryId = seed.CategoryId,
                latitude = 16.061234m,
                longitude = 108.247654m,
                address = (string?)null,
                description = (string?)null,
                indoorOutdoor = "Outdoor",
                averageVisitDurationMinutes = 60,
                hasShelter = false,
                openingHours = Array.Empty<object>(),
                tagIds = Array.Empty<int>(),
                expectedUpdatedAtUtc,
            });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("poi").GetProperty("id").GetInt64().Should().Be(seed.PoiId);
        body.RootElement.GetProperty("poi").GetProperty("status").GetString().Should().Be("Active");

        var stored = await LoadPoiAsync(factory, seed.PoiId);
        stored.Name.Should().Be("Route id wins");
        stored.Status.Should().Be(PointOfInterestStatus.Active);
        stored.CreatedById.Should().Be(seed.ActorId);
        (await factory.WithDbContextAsync(context =>
            context.PointsOfInterest.AnyAsync(poi => poi.Id == 999))).Should().BeFalse();
    }

    [Theory]
    [InlineData("\"Monday\"")]
    [InlineData("\"Sunday\"")]
    public async Task Put_DayOfWeekAsNonNumericString_Returns400(string dayOfWeekJson)
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var expectedUpdatedAtUtc = await GetUpdatedAtUtcAsync(client, seed.PoiId);

        var response = await PutRawAsync(client, seed, dayOfWeekJson, expectedUpdatedAtUtc);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    [Fact]
    public async Task Put_DayOfWeekAsInteger_Returns200()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.ActorId, UserRole.Staff);
        var expectedUpdatedAtUtc = await GetUpdatedAtUtcAsync(client, seed.PoiId);

        var response = await PutRawAsync(client, seed, "1", expectedUpdatedAtUtc);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("changedFields").EnumerateArray()
            .Select(item => item.GetString()).Should().BeEquivalentTo(["openingHours"]);
        var hour = body.RootElement.GetProperty("poi").GetProperty("openingHours")[0];
        hour.GetProperty("dayOfWeek").ValueKind.Should().Be(JsonValueKind.Number);
        hour.GetProperty("dayOfWeek").GetInt32().Should().Be(1);
    }

    private static Task<HttpResponseMessage> PutRawAsync(
        HttpClient client,
        SeedResult seed,
        string dayOfWeekJson,
        string expectedUpdatedAtUtc)
    {
        var requestJson = $$"""
            {
              "name": "My Khe Beach",
              "categoryId": {{seed.CategoryId}},
              "latitude": 16.061234,
              "longitude": 108.247654,
              "address": null,
              "description": null,
              "indoorOutdoor": "Outdoor",
              "averageVisitDurationMinutes": 60,
              "hasShelter": false,
              "openingHours": [
                { "dayOfWeek": {{dayOfWeekJson}}, "openTime": "08:00:00", "closeTime": "18:00:00", "isClosed": false }
              ],
              "tagIds": [],
              "expectedUpdatedAtUtc": "{{expectedUpdatedAtUtc}}"
            }
            """;

        return client.PutAsync(
            $"/api/v1/admin/pois/{seed.PoiId}",
            new StringContent(requestJson, Encoding.UTF8, "application/json"));
    }

    private static object ValidBody(int categoryId, string name, string expectedUpdatedAtUtc) => new
    {
        name,
        categoryId,
        latitude = 16.061234m,
        longitude = 108.247654m,
        address = (string?)null,
        description = (string?)null,
        indoorOutdoor = "Outdoor",
        averageVisitDurationMinutes = 60,
        hasShelter = false,
        openingHours = Array.Empty<object>(),
        tagIds = Array.Empty<int>(),
        expectedUpdatedAtUtc,
        confirmDuplicate = false,
        referenceSnapshotToken = (string?)null,
    };

    // Echoes the GET value verbatim, as the contract requires of clients.
    private static async Task<string> GetUpdatedAtUtcAsync(HttpClient client, long poiId)
    {
        var response = await client.GetAsync($"/api/v1/admin/pois/{poiId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("updatedAtUtc").GetString()!;
    }

    private static Task<PointOfInterest> LoadPoiAsync(TripMateApiFactory factory, long poiId) =>
        factory.WithDbContextAsync(context =>
            context.PointsOfInterest.AsNoTracking().SingleAsync(poi => poi.Id == poiId));

    private static Task<SeedResult> SeedAsync(
        TripMateApiFactory factory,
        UserRole actorRole = UserRole.Staff,
        AccountStatus actorStatus = AccountStatus.Active) =>
        factory.WithDbContextAsync(async context =>
        {
            var actor = new User
            {
                Email = $"{Guid.NewGuid():N}@example.com",
                FullName = "API Test Actor",
                Role = actorRole,
                Status = actorStatus,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime,
            };
            var category = PoiCategory.Create("Attraction", null);
            context.Users.Add(actor);
            context.PoiCategories.Add(category);
            await context.SaveChangesAsync();

            var poi = PointOfInterest.Create(
                category,
                "My Khe Beach",
                16.061234m,
                108.247654m,
                actor.Id,
                SeedTime);
            context.PointsOfInterest.Add(poi);
            await context.SaveChangesAsync();

            return new SeedResult(
                actor.Id,
                category.Id,
                poi.Id,
                poi.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        });

    private sealed record SeedResult(long ActorId, int CategoryId, long PoiId, string UpdatedAtUtc);
}