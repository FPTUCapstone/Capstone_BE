using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

using Swashbuckle.AspNetCore.Swagger;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.Routes;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Routes;

public class UpdateRouteEndpointTests
{
    private const string Path = "/api/v1/admin/routes";

    [Fact]
    public async Task StaffUpdate_IsPersistedWithAuditAndReturnsMsg140_AndListShapeIsUnchanged()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Path}/{seed.RouteId}");

        using var response = await client.PutAsJsonAsync($"{Path}/{seed.RouteId}", Body(seed, detail!.ConcurrencyToken) with { DistanceKm = 4.25m });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var updated = await response.Content.ReadFromJsonAsync<RouteDto>();
        updated!.MessageCode.Should().Be(RouteErrors.Msg140);
        updated.Message.Should().Be(RouteErrors.Updated);
        updated.ChangedFields.Should().Equal("distanceKm");
        updated.ConcurrencyToken.Should().NotBe(detail.ConcurrencyToken);
        await factory.WithDbContextAsync(async db =>
        {
            (await db.RouteSegments.SingleAsync(route => route.Id == seed.RouteId)).DistanceKm.Should().Be(4.25m);
            var audit = await db.AuditLogs.SingleAsync(row => row.ActionType == AuditActionTypes.RouteUpdate);
            audit.AffectedEntityId.Should().Be(seed.RouteId);
            return true;
        });
        // UC-54 contract guard: the list items must not gain the UC-55-only properties.
        using var list = JsonDocument.Parse(await client.GetStringAsync(Path));
        var item = list.RootElement.GetProperty("items").EnumerateArray().First();
        item.TryGetProperty("concurrencyToken", out _).Should().BeFalse();
        item.TryGetProperty("changedFields", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Get_ReturnsRouteWithConcurrencyTokenForInactiveRoute()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        await factory.WithDbContextAsync(async db =>
        {
            (await db.RouteSegments.Include(route => route.FromPoi).Include(route => route.ToPoi)
                .SingleAsync(route => route.Id == seed.RouteId)).DeactivateForEndpointReview(DateTimeOffset.UtcNow, "Endpoint deactivated.");
            await db.SaveChangesAsync();
            return true;
        });
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Staff);

        var detail = await client.GetFromJsonAsync<RouteDto>($"{Path}/{seed.RouteId}");

        detail!.Status.Should().Be(nameof(RouteStatus.Inactive));
        detail.RequiresReview.Should().BeTrue();
        detail.ReviewFlagReason.Should().Be("Endpoint deactivated.");
        detail.ConcurrencyToken.Should().MatchRegex("^[0-9A-F]{64}$");
    }

    [Theory]
    [InlineData(UserRole.Administrator)]
    [InlineData(UserRole.Traveler)]
    [InlineData(UserRole.TourOperator)]
    public async Task OtherRoles_Get_Put_Deactivate_Activate_Return403(UserRole role)
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory, role);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, role);

        foreach (var response in await SendAll(client, seed, "TOKEN"))
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            await Error(response, RouteErrors.Msg126);
            response.Dispose();
        }
    }

    [Fact]
    public async Task NoToken_Returns401_ForAllActions()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        using var client = factory.CreateClient();

        foreach (var response in await SendAll(client, seed, "TOKEN"))
        {
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            response.Dispose();
        }
    }

    [Fact]
    public async Task StaleToken_Returns409_RoutesStaleVersion()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Staff);

        using var put = await client.PutAsJsonAsync($"{Path}/{seed.RouteId}", Body(seed, "STALE") with { DistanceKm = 9m });
        using var deactivate = await client.PostAsJsonAsync($"{Path}/{seed.RouteId}/deactivate", new { concurrencyToken = "STALE" });

        put.StatusCode.Should().Be(HttpStatusCode.Conflict);
        await Error(put, RouteErrors.StaleVersion);
        deactivate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        await Error(deactivate, RouteErrors.StaleVersion);
    }

    [Fact]
    public async Task UnknownId_Returns404_ForAllActions()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Staff);

        foreach (var response in await SendAll(client, seed with { RouteId = 9999 }, "TOKEN"))
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            await Error(response, RouteErrors.NotFound);
            response.Dispose();
        }
    }

    [Theory]
    [InlineData("missing", "MSG01")]
    [InlineData("sameEndpoints", "MSG141")]
    [InlineData("inactiveEndpoint", "MSG141")]
    [InlineData("zeroDistance", "MSG143")]
    [InlineData("zeroDuration", "MSG143")]
    [InlineData("badMode", "Routes.InvalidInput")]
    public async Task InvalidBodies_Return400WithExactCodes_AndWriteNothing(string scenario, string code)
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Path}/{seed.RouteId}");
        var body = Body(seed, detail!.ConcurrencyToken);
        body = scenario switch
        {
            "missing" => body with { DistanceKm = null },
            "sameEndpoints" => body with { ToPoiId = seed.FromId },
            "inactiveEndpoint" => body with { ToPoiId = seed.InactivePoiId },
            "zeroDistance" => body with { DistanceKm = 0 },
            "zeroDuration" => body with { EstimatedDurationMinutes = 0 },
            _ => body with { TransportMode = "Unknown" },
        };

        using var response = await client.PutAsJsonAsync($"{Path}/{seed.RouteId}", body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await Error(response, code);
        await factory.WithDbContextAsync(async db =>
        {
            (await db.AuditLogs.CountAsync(row => row.ActionType == AuditActionTypes.RouteUpdate)).Should().Be(0);
            return true;
        });
    }

    [Fact]
    public async Task Duplicate_Returns409()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Path}/{seed.RouteId}");

        using var response = await client.PutAsJsonAsync($"{Path}/{seed.RouteId}",
            Body(seed, detail!.ConcurrencyToken) with { ToPoiId = seed.ThirdId });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        await Error(response, RouteErrors.DuplicateRoute);
    }

    [Fact]
    public async Task DeactivateThenDeactivate_Returns409AlreadyInactive_AndActivateRestores()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Path}/{seed.RouteId}");

        using var first = await client.PostAsJsonAsync($"{Path}/{seed.RouteId}/deactivate", new { concurrencyToken = detail!.ConcurrencyToken });
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var inactive = await first.Content.ReadFromJsonAsync<RouteDto>();
        inactive!.Status.Should().Be(nameof(RouteStatus.Inactive));
        using var second = await client.PostAsJsonAsync($"{Path}/{seed.RouteId}/deactivate", new { concurrencyToken = inactive.ConcurrencyToken });
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        await Error(second, RouteErrors.AlreadyInactive);
        using var activate = await client.PostAsJsonAsync($"{Path}/{seed.RouteId}/activate", new { concurrencyToken = inactive.ConcurrencyToken });
        activate.StatusCode.Should().Be(HttpStatusCode.OK);
        (await activate.Content.ReadFromJsonAsync<RouteDto>())!.Status.Should().Be(nameof(RouteStatus.Active));
    }

    [Fact]
    public async Task ActivateWithInactiveEndpoint_Returns400Msg141()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        await factory.WithDbContextAsync(async db =>
        {
            var route = await db.RouteSegments.SingleAsync(item => item.Id == seed.RouteId);
            route.Deactivate();
            (await db.PointsOfInterest.SingleAsync(poi => poi.Id == seed.ToId)).TryDeactivate(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            return true;
        });
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Path}/{seed.RouteId}");

        using var response = await client.PostAsJsonAsync($"{Path}/{seed.RouteId}/activate", new { concurrencyToken = detail!.ConcurrencyToken });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await Error(response, RouteErrors.Msg141);
    }

    [Fact]
    public async Task ClientSentStatus_IsIgnored()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await Seed(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Path}/{seed.RouteId}");

        using var response = await client.PutAsJsonAsync($"{Path}/{seed.RouteId}", new
        {
            fromPoiId = seed.FromId,
            toPoiId = seed.ToId,
            distanceKm = 2.5m,
            estimatedDurationMinutes = 10,
            transportMode = "Car",
            routeNote = "Edited",
            status = "Inactive",
            concurrencyToken = detail!.ConcurrencyToken,
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<RouteDto>())!.Status.Should().Be(nameof(RouteStatus.Active));
    }

    [Fact]
    public async Task OpenApi_DescribesUpdateContract()
    {
        await using var factory = new TripMateApiFactory();
        var provider = factory.Services.GetRequiredService<ISwaggerProvider>();
        var serialized = await provider.GetSwagger("v1").SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_0);
        using var json = JsonDocument.Parse(serialized);
        var paths = json.RootElement.GetProperty("paths");
        var item = paths.GetProperty($"{Path}/{{id}}");
        foreach (var code in new[] { "200", "401", "403", "404" }) item.GetProperty("get").GetProperty("responses").TryGetProperty(code, out _).Should().BeTrue();
        foreach (var code in new[] { "200", "400", "401", "403", "404", "409", "503" }) item.GetProperty("put").GetProperty("responses").TryGetProperty(code, out _).Should().BeTrue();
        foreach (var action in new[] { "deactivate", "activate" })
            foreach (var code in new[] { "200", "400", "401", "403", "404", "409", "503" })
                paths.GetProperty($"{Path}/{{id}}/{action}").GetProperty("post").GetProperty("responses").TryGetProperty(code, out _).Should().BeTrue();
        var schema = json.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(nameof(UpdateRouteCommand));
        schema.GetProperty("required").EnumerateArray().Select(value => value.GetString()).Should()
            .BeEquivalentTo("fromPoiId", "toPoiId", "distanceKm", "estimatedDurationMinutes", "transportMode", "concurrencyToken");
        var properties = schema.GetProperty("properties");
        properties.GetProperty("transportMode").GetProperty("enum").EnumerateArray().Select(value => value.GetString())
            .Should().Equal("Walking", "Motorbike", "Car", "PublicTransit");
        properties.GetProperty("routeNote").GetProperty("maxLength").GetInt32().Should().Be(2000);
        properties.TryGetProperty("id", out _).Should().BeFalse();
    }

    [Fact]
    public async Task OpenApi_MarksConcurrencyTokenRequiredForStatusActions()
    {
        await using var factory = new TripMateApiFactory();
        var provider = factory.Services.GetRequiredService<ISwaggerProvider>();
        var serialized = await provider.GetSwagger("v1").SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_0);
        using var json = JsonDocument.Parse(serialized);
        var schema = json.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(nameof(RouteStatusRequest));

        schema.GetProperty("required").EnumerateArray().Select(value => value.GetString()).Should().BeEquivalentTo("concurrencyToken");
        schema.GetProperty("properties").GetProperty("concurrencyToken").GetProperty("type").GetString().Should().Be("string");
    }

    private static async Task<List<HttpResponseMessage>> SendAll(HttpClient client, SeedResult seed, string token) =>
    [
        await client.GetAsync($"{Path}/{seed.RouteId}"),
        await client.PutAsJsonAsync($"{Path}/{seed.RouteId}", Body(seed, token)),
        await client.PostAsJsonAsync($"{Path}/{seed.RouteId}/deactivate", new { concurrencyToken = token }),
        await client.PostAsJsonAsync($"{Path}/{seed.RouteId}/activate", new { concurrencyToken = token }),
    ];

    private static async Task Error(HttpResponseMessage response, string code)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("errorCode").GetString().Should().Be(code);
    }

    private sealed record UpdateBody(long? FromPoiId, long? ToPoiId, decimal? DistanceKm,
        int? EstimatedDurationMinutes, string? TransportMode, string? RouteNote, string? ConcurrencyToken);

    private static UpdateBody Body(SeedResult seed, string? token) =>
        new(seed.FromId, seed.ToId, 2.5m, 10, "Car", null, token);

    private static Task<SeedResult> Seed(TripMateApiFactory factory, UserRole role = UserRole.Staff) =>
        factory.WithDbContextAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var user = new User { Role = role, Status = AccountStatus.Active, FullName = "Route Staff", Email = $"{Guid.NewGuid():N}@example.com" };
            var category = PoiCategory.Create("Route attraction", null);
            db.Users.Add(user); db.PoiCategories.Add(category); await db.SaveChangesAsync();
            var from = PointOfInterest.Create(category, "Origin", 16m, 108m, user.Id, now);
            var to = PointOfInterest.Create(category, "Destination", 16.1m, 108.1m, user.Id, now);
            var third = PointOfInterest.Create(category, "Third", 16.3m, 108.3m, user.Id, now);
            var inactive = PointOfInterest.Create(category, "Inactive", 16.2m, 108.2m, user.Id, now);
            inactive.TryDeactivate(now);
            db.PointsOfInterest.AddRange(from, to, third, inactive); await db.SaveChangesAsync();
            var route = RouteSegment.Create(from, to, 2.5m, 10, TransportMode.Car, null, user.Id, Guid.NewGuid(), now);
            var other = RouteSegment.Create(from, third, 3m, 12, TransportMode.Car, null, user.Id, Guid.NewGuid(), now);
            db.RouteSegments.AddRange(route, other); await db.SaveChangesAsync();
            return new SeedResult(user.Id, route.Id, from.Id, to.Id, third.Id, inactive.Id);
        });

    private sealed record SeedResult(long UserId, long RouteId, long FromId, long ToId, long ThirdId, long InactivePoiId);
}