using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Routes;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Routing;

namespace TripMate.Api.IntegrationTests.Routes;

[Collection(nameof(TripMateApiFactory))]
public sealed class UpdateRouteSqlServerTests
{
    private const string Endpoint = "/api/v1/admin/routes";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Put_PersistsChangeAndAudit_InOneTransaction()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await CreateRouteSqlServerTests.SeedAsync(database);
        var routeId = await CreateRoute(database, seed, seed.FromId, seed.ToId, 12.5m, 23);
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer, database.ConnectionString);
        using var client = CreateJwtClient(factory, seed.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Endpoint}/{routeId}");

        using var response = await client.PutAsJsonAsync($"{Endpoint}/{routeId}", Body(seed, detail!.ConcurrencyToken, 14.75m, 31));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await database.ExecuteScalarAsync<decimal>($"SELECT distance_km FROM catalog.RouteSegments WHERE segment_id = {routeId};")).Should().Be(14.75m);
        (await database.ExecuteScalarAsync<int>($"SELECT est_duration_minutes FROM catalog.RouteSegments WHERE segment_id = {routeId};")).Should().Be(31);
        (await database.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM dbo.AuditLogs WHERE action_type = 'ROUTE_UPDATE' AND affected_entity_id = {routeId};")).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Put_ToExistingTriple_Returns409_AndUniqueIndexHolds()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await CreateRouteSqlServerTests.SeedAsync(database);
        var routeId = await CreateRoute(database, seed, seed.FromId, seed.ToId, 12.5m, 23);
        var reverseId = await CreateRoute(database, seed, seed.ToId, seed.FromId, 11m, 31);
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer, database.ConnectionString);
        using var client = CreateJwtClient(factory, seed.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Endpoint}/{routeId}");

        using var response = await client.PutAsJsonAsync($"{Endpoint}/{routeId}",
            Body(seed, detail!.ConcurrencyToken, 12.5m, 23) with { FromPoiId = seed.ToId, ToPoiId = seed.FromId });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await database.ExecuteScalarAsync<int>($"SELECT from_poi_id FROM catalog.RouteSegments WHERE segment_id = {routeId};")).Should().Be((int)seed.FromId);
        (await database.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM dbo.AuditLogs WHERE action_type = 'ROUTE_UPDATE';")).Should().Be(0);
        // The database unique index is the backstop behind the handler's duplicate check.
        var collide = () => database.ExecuteNonQueryAsync(
            $"UPDATE catalog.RouteSegments SET from_poi_id = {seed.ToId}, to_poi_id = {seed.FromId} WHERE segment_id = {routeId};");
        await collide.Should().ThrowAsync<SqlException>();
        reverseId.Should().NotBe(routeId);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ConcurrentPutsWithSameToken_OneSucceedsOneStale()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await CreateRouteSqlServerTests.SeedAsync(database);
        var routeId = await CreateRoute(database, seed, seed.FromId, seed.ToId, 12.5m, 23);
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer, database.ConnectionString);
        using var first = CreateJwtClient(factory, seed.Staff);
        using var second = CreateJwtClient(factory, seed.Staff);
        var detail = await first.GetFromJsonAsync<RouteDto>($"{Endpoint}/{routeId}");

        var responses = await Task.WhenAll(
            first.PutAsJsonAsync($"{Endpoint}/{routeId}", Body(seed, detail!.ConcurrencyToken, 13m, 24)),
            second.PutAsJsonAsync($"{Endpoint}/{routeId}", Body(seed, detail.ConcurrencyToken, 15m, 26)));

        responses.Select(response => response.StatusCode).Order().Should().Equal(HttpStatusCode.OK, HttpStatusCode.Conflict);
        (await database.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM dbo.AuditLogs WHERE action_type = 'ROUTE_UPDATE';")).Should().Be(1);
        foreach (var response in responses) response.Dispose();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Deactivate_RemovesRouteFromCatalogRouteDurationProvider()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await CreateRouteSqlServerTests.SeedAsync(database);
        var routeId = await CreateRoute(database, seed, seed.FromId, seed.ToId, 12.5m, 23);
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer, database.ConnectionString);
        using var client = CreateJwtClient(factory, seed.Staff);
        (await Minutes(database)).Should().Be(23);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Endpoint}/{routeId}");

        using var response = await client.PostAsJsonAsync($"{Endpoint}/{routeId}/deactivate", new { concurrencyToken = detail!.ConcurrencyToken });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Minutes(database)).Should().Be(99, "an Inactive route must fall back to the map provider");
        (await database.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.AuditLogs WHERE action_type = 'ROUTE_DEACTIVATE';")).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Update_DistanceDuration_IsSeenByCatalogRouteDurationProvider()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await CreateRouteSqlServerTests.SeedAsync(database);
        var routeId = await CreateRoute(database, seed, seed.FromId, seed.ToId, 12.5m, 23);
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer, database.ConnectionString);
        using var client = CreateJwtClient(factory, seed.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Endpoint}/{routeId}");

        using var response = await client.PutAsJsonAsync($"{Endpoint}/{routeId}", Body(seed, detail!.ConcurrencyToken, 12.5m, 41));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Minutes(database)).Should().Be(41);
    }

    [SqlServerTheory]
    [Trait("Category", "SqlServer")]
    [InlineData("12.5")]
    [InlineData("5")]
    public async Task PutResponseToken_IsAcceptedByTheNextAction(string distance)
    {
        // Regression: the token returned after a PUT must equal the token recomputed after a database reload
        // (decimal(6,2) turns 12.5 into 12.50), otherwise the next action fails with a false StaleVersion.
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await CreateRouteSqlServerTests.SeedAsync(database);
        var routeId = await CreateRoute(database, seed, seed.FromId, seed.ToId, 12.5m, 23);
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer, database.ConnectionString);
        using var client = CreateJwtClient(factory, seed.Staff);
        var detail = await client.GetFromJsonAsync<RouteDto>($"{Endpoint}/{routeId}");
        var sent = decimal.Parse(distance, System.Globalization.CultureInfo.InvariantCulture);

        using var put = await client.PutAsJsonAsync($"{Endpoint}/{routeId}", Body(seed, detail!.ConcurrencyToken, sent, 24));
        put.StatusCode.Should().Be(HttpStatusCode.OK);
        var saved = await put.Content.ReadFromJsonAsync<RouteDto>();
        using var second = await client.PutAsJsonAsync($"{Endpoint}/{routeId}", Body(seed, saved!.ConcurrencyToken, sent, 25));
        second.StatusCode.Should().Be(HttpStatusCode.OK, "a second save with the PUT response token must not be stale");
        var again = await second.Content.ReadFromJsonAsync<RouteDto>();
        using var deactivate = await client.PostAsJsonAsync($"{Endpoint}/{routeId}/deactivate", new { concurrencyToken = again!.ConcurrencyToken });

        deactivate.StatusCode.Should().Be(HttpStatusCode.OK, "deactivate with the PUT response token must not be stale");
    }

    private static async Task<int> Minutes(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var matrix = await new CatalogRouteDurationProvider(context, new FixedFallbackProvider()).GetMatrixAsync(
            [new RoutePoint(16.06m, 108.20m), new RoutePoint(16.10m, 108.25m)], TransportMode.Car, default);
        return matrix.GetMinutes(0, 1);
    }

    private static async Task<long> CreateRoute(SqlServerTestDatabase database, CreateRouteSqlServerTests.Seed seed,
        long from, long to, decimal distance, int minutes)
    {
        await using var context = database.CreateDbContext();
        var result = await new CreateRouteCommandHandler(context, new Staff(seed.Staff.Id), new TestClock()).Handle(
            new CreateRouteCommand
            {
                FromPoiId = from,
                ToPoiId = to,
                DistanceKm = distance,
                EstimatedDurationMinutes = minutes,
                TransportMode = nameof(TransportMode.Car),
                IdempotencyKey = Guid.NewGuid(),
            }, default);
        result.IsSuccess.Should().BeTrue();
        return result.Value.Id;
    }

    private sealed record UpdateBody(long? FromPoiId, long? ToPoiId, decimal? DistanceKm,
        int? EstimatedDurationMinutes, string? TransportMode, string? RouteNote, string? ConcurrencyToken);

    private static UpdateBody Body(CreateRouteSqlServerTests.Seed seed, string? token, decimal distance, int minutes) =>
        new(seed.FromId, seed.ToId, distance, minutes, nameof(TransportMode.Car), null, token);

    private static HttpClient CreateJwtClient(TripMateApiFactory factory, User user)
    {
        var jwt = factory.Services.GetRequiredService<IJwtTokenService>();
        return factory.CreateJwtClient(jwt.GenerateAccessToken(user).Token);
    }

    private sealed class TestClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class Staff(long userId) : ICurrentUserService
    {
        public long? UserId => userId;
        public string? Role => nameof(UserRole.Staff);
    }

    private sealed class FixedFallbackProvider : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(IReadOnlyList<RoutePoint> points, TransportMode mode, CancellationToken ct) =>
            Task.FromResult(RouteDurationMatrix.Create(new[,] { { 0, 99 }, { 99, 0 } }, unreachable: null, meters: new[,] { { 0, 99000 }, { 99000, 0 } }));
    }
}