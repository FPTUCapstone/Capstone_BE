using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public sealed class UpdatePoiVisitTipsEndpointTests
{
    private static readonly object Body = new
    {
        visitTips = "Nên đi buổi tối.",
        expectedUpdatedAtUtc = "2026-12-12T00:00:00Z",
    };

    [Fact]
    public async Task PutVisitTips_WithoutAuthentication_ReturnsUnauthorized()
    {
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer);
        using var client = factory.CreateClient();

        using var response = await client.PutAsJsonAsync("/api/v1/admin/pois/1/visit-tips", Body);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(UserRole.Traveler)]
    [InlineData(UserRole.TourOperator)]
    public async Task PutVisitTips_ForANonManagerRole_ReturnsForbidden(UserRole role)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(42, role);

        using var response = await client.PutAsJsonAsync("/api/v1/admin/pois/1/visit-tips", Body);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PutVisitTips_WithTooLongText_ReturnsBadRequest()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Staff);

        using var response = await client.PutAsJsonAsync(
            "/api/v1/admin/pois/1/visit-tips",
            new { visitTips = new string('a', 1001), expectedUpdatedAtUtc = "2026-12-12T00:00:00Z" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
