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

[Collection(nameof(TripMateApiFactory))]
public sealed class OperatorTourTravelTimeWarningsTests
{
    [Fact]
    public async Task CreateUpdateGetPreview_AndProviderFailure_PreserveDraftAndEnforceOwnership()
    {
        bool failProvider = true;
        await using var factory = new TripMateApiFactory(configureTestServices: services =>
        {
            services.RemoveAll<IRouteDurationProvider>();
            services.AddScoped<IRouteDurationProvider>(_ => new ConfigurableRouteProvider((_, _, _) =>
            {
                if (failProvider)
                {
                    throw new RouteDurationProviderException("Mapbox", RouteDurationProviderFailureKind.Timeout, "504", new TimeoutException("504"));
                }

                return Task.FromResult(RouteDurationMatrix.Create(new[,] { { 0, 120 }, { 120, 0 } }));
            }));
        });

        var seed = await SeedAsync(factory);
        using var ownerClient = factory.CreateAuthenticatedClient(seed.OperatorId, UserRole.TourOperator);
        using var otherClient = factory.CreateAuthenticatedClient(seed.OtherOperatorId, UserRole.TourOperator);
        using var travelerClient = factory.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);

        var createBody = new
        {
            title = "Travel Warning Tour",
            description = "Testing travel time feasibility warnings",
            basePrice = 1_500_000m,
            durationDays = 1,
            destinationIds = new[] { seed.DestinationId },
            cancellationPolicyTemplateId = seed.PolicyTemplateId,
            transportMode = "Car",
            itineraryItems = new[]
            {
                new { dayNo = 1, sequenceNo = 1, poiId = seed.PoiAId, plannedTime = "08:00:00", stayDurationMinutes = 60, notes = (string?)null },
                new { dayNo = 1, sequenceNo = 2, poiId = seed.PoiBId, plannedTime = "09:15:00", stayDurationMinutes = 60, notes = (string?)null },
            },
            schedules = new[]
            {
                new
                {
                    startAtUtc = DateTimeOffset.UtcNow.AddDays(5),
                    endAtUtc = DateTimeOffset.UtcNow.AddDays(5).AddHours(8),
                    meetingPoint = "Central Gate",
                    totalCapacity = 20,
                    minimumCapacity = 1,
                },
            },
        };

        // 1. Provider timeout during Create: Draft is persisted (201), warning is travel_time_unverifiable
        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/operator/tours")
        {
            Content = JsonContent.Create(createBody),
        };
        createReq.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var createRes = await ownerClient.SendAsync(createReq);
        createRes.StatusCode.Should().Be(HttpStatusCode.Created, await createRes.Content.ReadAsStringAsync());

        using var createJson = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync());
        long tourId = createJson.RootElement.GetProperty("tourId").GetInt64();
        createJson.RootElement.GetProperty("warnings").EnumerateArray()
            .Should().Contain(w => w.GetProperty("code").GetString() == "travel_time_unverifiable"
                && w.GetProperty("reason").GetString() == "route_provider_unavailable");

        // 2. Provider recovers: GET and preview report insufficient_travel_time (need 120, have 15, shortfall 105)
        failProvider = false;
        using var getRes = await ownerClient.GetAsync($"/api/v1/operator/tours/{tourId}");
        getRes.StatusCode.Should().Be(HttpStatusCode.OK);
        using var getJson = JsonDocument.Parse(await getRes.Content.ReadAsStringAsync());
        getJson.RootElement.GetProperty("transportMode").GetString().Should().Be("Car");
        var shortfallWarning = getJson.RootElement.GetProperty("warnings").EnumerateArray()
            .Single(w => w.GetProperty("code").GetString() == "insufficient_travel_time");
        shortfallWarning.GetProperty("requiredTravelMinutes").GetInt32().Should().Be(120);
        shortfallWarning.GetProperty("availableMinutes").GetInt32().Should().Be(15);
        shortfallWarning.GetProperty("shortfallMinutes").GetInt32().Should().Be(105);

        using var previewRes = await ownerClient.PostAsJsonAsync("/api/v1/operator/tours/itinerary-warnings", new
        {
            transportMode = "Car",
            durationDays = 1,
            itineraryItems = new[]
            {
                new { dayNo = 1, sequenceNo = 1, poiId = seed.PoiAId, plannedTime = "08:00:00", stayDurationMinutes = 60 },
                new { dayNo = 1, sequenceNo = 2, poiId = seed.PoiBId, plannedTime = "09:15:00", stayDurationMinutes = 60 },
            },
        });
        previewRes.StatusCode.Should().Be(HttpStatusCode.OK);
        using var previewJson = JsonDocument.Parse(await previewRes.Content.ReadAsStringAsync());
        previewJson.RootElement.GetProperty("warnings").EnumerateArray()
            .Should().Contain(w => w.GetProperty("code").GetString() == "insufficient_travel_time"
                && w.GetProperty("shortfallMinutes").GetInt32() == 105);

        // 3. Another operator cannot read or update; non-operator cannot preview
        (await otherClient.GetAsync($"/api/v1/operator/tours/{tourId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await travelerClient.PostAsJsonAsync("/api/v1/operator/tours/itinerary-warnings", new
        {
            transportMode = "Car",
            durationDays = 1,
            itineraryItems = Array.Empty<object>(),
        })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 4. Update schedule stop B to 11:00 -> exactly 120m available -> shortfall warning disappears
        using var updateRes = await ownerClient.PutAsJsonAsync($"/api/v1/operator/tours/{tourId}", new
        {
            title = "Travel Warning Tour",
            description = "Testing travel time feasibility warnings",
            basePrice = 1_500_000m,
            durationDays = 1,
            destinationIds = new[] { seed.DestinationId },
            cancellationPolicyTemplateId = seed.PolicyTemplateId,
            transportMode = "Car",
            itineraryItems = new[]
            {
                new { dayNo = 1, sequenceNo = 1, poiId = seed.PoiAId, plannedTime = "08:00:00", stayDurationMinutes = 60, notes = (string?)null },
                new { dayNo = 1, sequenceNo = 2, poiId = seed.PoiBId, plannedTime = "11:00:00", stayDurationMinutes = 60, notes = (string?)null },
            },
            schedules = createBody.schedules,
        });
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK);
        using var updateJson = JsonDocument.Parse(await updateRes.Content.ReadAsStringAsync());
        updateJson.RootElement.GetProperty("warnings").EnumerateArray()
            .Should().NotContain(w => w.GetProperty("code").GetString() == "insufficient_travel_time");
    }

    private sealed class ConfigurableRouteProvider(
        Func<IReadOnlyList<RoutePoint>, TransportMode, CancellationToken, Task<RouteDurationMatrix>> execute) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken) =>
            execute(points, transportMode, cancellationToken);
    }

    private static async Task<(long OperatorId, long OtherOperatorId, long TravelerId, long DestinationId, long PolicyTemplateId, long PoiAId, long PoiBId)> SeedAsync(TripMateApiFactory factory) =>
        await factory.WithDbContextAsync(async db =>
        {
            var op1 = new User { Email = "op1@test.local", FullName = "Op1", Role = UserRole.TourOperator, Status = AccountStatus.Active };
            var op2 = new User { Email = "op2@test.local", FullName = "Op2", Role = UserRole.TourOperator, Status = AccountStatus.Active };
            var traveler = new User { Email = "trav@test.local", FullName = "Trav", Role = UserRole.Traveler, Status = AccountStatus.Active };
            db.Users.AddRange(op1, op2, traveler);
            await db.SaveChangesAsync();

            db.OperatorProfiles.AddRange(
                new OperatorProfile { UserId = op1.Id, User = op1, CompanyName = "Op1 Co", TaxCode = "T1", BusinessLicenseNo = "L1", ApprovalStatus = OperatorApprovalStatus.Approved },
                new OperatorProfile { UserId = op2.Id, User = op2, CompanyName = "Op2 Co", TaxCode = "T2", BusinessLicenseNo = "L2", ApprovalStatus = OperatorApprovalStatus.Approved });

            var dest = (Destination)Activator.CreateInstance(typeof(Destination), nonPublic: true)!;
            typeof(Destination).GetProperty(nameof(Destination.Name))!.SetValue(dest, "Da Nang");
            db.Destinations.Add(dest);

            var poiCategory = PoiCategory.Create("Sightseeing", null);
            db.PoiCategories.Add(poiCategory);

            var policy = CancellationPolicyTemplate.Create(
                "Standard",
                "Standard policy",
                DateTimeOffset.UtcNow,
                [
                    CancellationPolicyTemplateRule.Create(30, 0m),
                    CancellationPolicyTemplateRule.Create(7, 50m),
                ]);
            db.CancellationPolicyTemplates.Add(policy);
            await db.SaveChangesAsync();

            var poiA = PointOfInterest.Create(poiCategory, "Han Market", 16.068m, 108.224m, op1.Id, DateTimeOffset.UtcNow);
            var poiB = PointOfInterest.Create(poiCategory, "My Khe Beach", 16.059m, 108.246m, op1.Id, DateTimeOffset.UtcNow);
            db.PointsOfInterest.AddRange(poiA, poiB);
            await db.SaveChangesAsync();

            return (op1.Id, op2.Id, traveler.Id, dest.Id, policy.Id, poiA.Id, poiB.Id);
        });
}
