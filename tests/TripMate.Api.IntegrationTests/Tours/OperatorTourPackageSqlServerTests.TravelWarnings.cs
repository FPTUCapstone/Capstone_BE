using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Tours;

public sealed partial class OperatorTourPackageSqlServerTests
{
    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TravelWarningMigration_ReapplyingTwice_PreservesNullableTransportColumns()
    {
        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();
        await SqlServerTestDatabase.ApplyCurrentSchemaAsync(database.ConnectionString,
            SqlServerTestDatabase.DefaultSchemaPath(), SqlServerTestDatabase.DefaultMigrationsDirectory());
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TripMate.slnx")))
        {
            directory = directory.Parent;
        }
        var migration = Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository not found."),
            "database", "migrations", "20261129_add_tour_transport_modes.sql");
        await database.ExecuteScriptAsync(migration);
        await database.ExecuteScriptAsync(migration);

        (await database.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM sys.columns
            WHERE is_nullable = 1 AND (
                (object_id = OBJECT_ID(N'commerce.Tours') AND name = N'transport_mode') OR
                (object_id = OBJECT_ID(N'commerce.TourItineraryItems') AND name = N'transport_mode_to_next') OR
                (object_id = OBJECT_ID(N'commerce.TourPendingChangeSets') AND name = N'transport_mode'));
            """)).Should().Be(3);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TravelWarnings_ProviderFailureSavesDraft_ReplayGetUpdatePreserveModesAndRecalculate()
    {
        await using var database = await SqlServerTestDatabase.CreateEmptyAsync();
        await SqlServerTestDatabase.ApplyCurrentSchemaAsync(database.ConnectionString,
            SqlServerTestDatabase.DefaultSchemaPath(), SqlServerTestDatabase.DefaultMigrationsDirectory());
        var seed = await SeedAsync(database);
        long targetPoiId;
        await using (var db = database.CreateDbContext())
        {
            var category = await db.PoiCategories.FirstAsync();
            var target = PointOfInterest.Create(category, "UC35 travel target", 21.06m, 105.9m, seed.OperatorId, DateTimeOffset.UtcNow);
            db.PointsOfInterest.Add(target);
            await db.SaveChangesAsync();
            targetPoiId = target.Id;
        }

        bool providerFails = true;
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString,
            configureTestServices: services =>
            {
                services.RemoveAll<IRouteDurationProvider>();
                services.AddSingleton<IRouteDurationProvider>(new TravelWarningTestProvider(() => providerFails));
            });
        using var client = factory.CreateAuthenticatedClient(seed.OperatorId, UserRole.TourOperator);
        var key = Guid.NewGuid();

        object Body(string targetTime) => new
        {
            title = "SQL travel warning draft",
            description = "SQL persisted modes and nonblocking route warnings",
            basePrice = 1000000m,
            durationDays = 1,
            destinationIds = seed.DestinationIds,
            cancellationPolicyTemplateId = seed.PolicyTemplateId,
            transportMode = "Walking",
            itineraryItems = new[]
            {
                new { dayNo = 1, sequenceNo = 1, poiId = seed.PoiId, plannedTime = "08:00:00", stayDurationMinutes = 60, transportModeToNext = (string?)"Car" },
                new { dayNo = 1, sequenceNo = 2, poiId = targetPoiId, plannedTime = targetTime, stayDurationMinutes = 60, transportModeToNext = (string?)null },
            },
            schedules = new[]
            {
                new { startAtUtc = seed.DepartureStartUtc, endAtUtc = seed.DepartureStartUtc.AddHours(8), totalCapacity = 12, minimumCapacity = 1 },
            },
        };

        async Task<HttpResponseMessage> CreateAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/operator/tours") { Content = JsonContent.Create(Body("09:15:00")) };
            request.Headers.Add("Idempotency-Key", key.ToString());
            return await client.SendAsync(request);
        }

        using var created = await CreateAsync();
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        long tourId = createdJson.RootElement.GetProperty("tourId").GetInt64();
        createdJson.RootElement.GetProperty("warnings").EnumerateArray().Should().Contain(w =>
            w.GetProperty("code").GetString() == "travel_time_unverifiable" && w.GetProperty("reason").GetString() == "route_provider_unavailable");

        providerFails = false;
        using var replay = await CreateAsync();
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        ReadLong(await replay.Content.ReadAsStringAsync(), "tourId").Should().Be(tourId);

        using var detail = await client.GetAsync($"/api/v1/operator/tours/{tourId}");
        detail.StatusCode.Should().Be(HttpStatusCode.OK);
        using var detailJson = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        detailJson.RootElement.GetProperty("transportMode").GetString().Should().Be("Walking");
        detailJson.RootElement.GetProperty("itineraryItems")[0].GetProperty("transportModeToNext").GetString().Should().Be("Car");
        detailJson.RootElement.GetProperty("warnings").EnumerateArray().Should().Contain(w =>
            w.GetProperty("code").GetString() == "insufficient_travel_time" && w.GetProperty("shortfallMinutes").GetInt64() == 105);

        using var updated = await client.PutAsJsonAsync($"/api/v1/operator/tours/{tourId}", Body("11:00:00"));
        updated.StatusCode.Should().Be(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        using var updatedJson = JsonDocument.Parse(await updated.Content.ReadAsStringAsync());
        updatedJson.RootElement.GetProperty("warnings").EnumerateArray().Should().NotContain(w =>
            w.GetProperty("code").GetString() == "insufficient_travel_time");

        await using var verification = database.CreateDbContext();
        (await verification.Tours.SingleAsync(t => t.Id == tourId)).TransportMode.Should().Be(TransportMode.Walking);
        (await verification.TourItineraryItems.SingleAsync(i => i.TourId == tourId && i.SequenceNo == 1))
            .TransportModeToNext.Should().Be(TransportMode.Car);
        (await verification.Tours.CountAsync(t => t.Title == "SQL travel warning draft")).Should().Be(1);
    }

    private sealed class TravelWarningTestProvider(Func<bool> fails) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(IReadOnlyList<RoutePoint> points, TransportMode transportMode, CancellationToken cancellationToken)
        {
            if (fails()) throw new TimeoutException("QA provider timeout");
            transportMode.Should().Be(TransportMode.Car, "per-leg override takes priority over the tour default");
            return Task.FromResult(RouteDurationMatrix.Create(new[,] { { 0, 120 }, { 120, 0 } }));
        }
    }
}
