using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Scheduling;

/// <summary>QA 2026-12-19 F07: GET /api/v1/scheduling-requests/{id} gives a traveler their own planning input.</summary>
public sealed class GetSchedulingRequestInputEndpointTests
{
    [Fact]
    public async Task Get_AsTheOwner_Returns200WithTheInput_AndAnotherTravelerGets404()
    {
        using var factory = new TripMateApiFactory();
        var requestId = await factory.WithDbContextAsync(async db =>
        {
            var request = SchedulingRequest.Create(
                42, Guid.NewGuid(), new string('a', SchedulingRequest.RequestHashLength),
                new DateTimeOffset(2026, 12, 22, 1, 0, 0, TimeSpan.Zero), "Asia/Ho_Chi_Minh",
                16.0700m, 108.2240m, 16.0612m, 108.2270m, null, true, 480, TransportMode.Car, 10m, null, "[]",
                RestPreference.Auto, new DateTimeOffset(2026, 12, 21, 1, 0, 0, TimeSpan.Zero), "Nang Capsule Hostel");
            db.SchedulingRequests.Add(request);
            await db.SaveChangesAsync();
            return request.Id;
        });
        var url = $"/api/v1/scheduling-requests/{requestId}";

        using var owner = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        using var response = await owner.GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        root.GetProperty("start").GetProperty("name").GetString().Should().Be("Nang Capsule Hostel");
        root.GetProperty("availableMinutes").GetInt32().Should().Be(480);
        root.GetProperty("transportMode").GetString().Should().Be("Car");
        root.GetProperty("trip").ValueKind.Should().Be(JsonValueKind.Null);

        using var stranger = factory.CreateAuthenticatedClient(43, UserRole.Traveler);
        (await stranger.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}