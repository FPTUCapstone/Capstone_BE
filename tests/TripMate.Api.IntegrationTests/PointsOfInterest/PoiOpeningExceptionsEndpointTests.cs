using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

/// <summary>UC-52 batch D: the special days of a POI are for Staff and Administrators only.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class PoiOpeningExceptionsEndpointTests
{
    private const string Url = "/api/v1/admin/pois/1/opening-exceptions";
    private static readonly object ClosedDay = new { isClosed = true, note = "Tết" };

    [Fact]
    public async Task List_WithoutAuthentication_ReturnsUnauthorized()
    {
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(UserRole.Traveler)]
    [InlineData(UserRole.TourOperator)]
    public async Task Put_ForANonManagerRole_ReturnsForbidden(UserRole role)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(42, role);

        using var response = await client.PutAsJsonAsync($"{Url}/2027-02-06", ClosedDay);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Put_ClosedDayWithTimes_ReturnsBadRequest()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Staff);

        using var response = await client.PutAsJsonAsync(
            $"{Url}/2027-02-06",
            new { isClosed = true, openTime = "08:00:00", closeTime = "10:00:00" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Delete_WithAnInvalidDate_ReturnsBadRequestOrNotFound()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Staff);

        using var response = await client.DeleteAsync($"{Url}/not-a-date");

        response.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.NotFound);
    }
}