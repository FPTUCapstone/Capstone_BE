using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public sealed class UpdatePoiContactEndpointTests
{
    private static readonly object Body = new
    {
        phoneNumber = "0236 3616 226",
        websiteUrl = "https://madamelan.vn/",
        expectedUpdatedAtUtc = "2026-12-12T00:00:00Z",
    };

    [Fact]
    public async Task PutContact_RejectsIncompleteMapOverrideAndInvalidPaths()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Administrator);
        object[] invalid = [new { url = "https://www.google.com/maps?cid=123" },
            new { url = "https://www.google.com/maps/placebo", placeId = "" },
            new { url = "https://www.google.com/maps?foo=bar", placeId = "" }];
        foreach (var googleMaps in invalid)
        {
            using var response = await client.PutAsJsonAsync("/api/v1/admin/pois/1/contact",
                new { googleMaps, expectedUpdatedAtUtc = "2026-12-12T00:00:00Z" });
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task PutContact_WithoutAuthentication_ReturnsUnauthorized()
    {
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer);
        using var client = factory.CreateClient();

        using var response = await client.PutAsJsonAsync("/api/v1/admin/pois/1/contact", Body);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(UserRole.Traveler)]
    [InlineData(UserRole.TourOperator)]
    public async Task PutContact_ForANonManagerRole_ReturnsForbidden(UserRole role)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(42, role);

        using var response = await client.PutAsJsonAsync("/api/v1/admin/pois/1/contact", Body);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PutContact_WithAnInvalidWebsite_ReturnsBadRequest()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Staff);

        using var response = await client.PutAsJsonAsync(
            "/api/v1/admin/pois/1/contact",
            new { phoneNumber = (string?)null, websiteUrl = "javascript:alert(1)", expectedUpdatedAtUtc = "2026-12-12T00:00:00Z" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}