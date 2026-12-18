using System.Net;
using System.Text.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public class SearchPointsOfInterestEndpointTests
{
    private static readonly DateTimeOffset SeedTime =
        new(2026, 9, 14, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Get_AsTraveler_ReturnsOnlySelectableContract()
    {
        await using var factory = new TripMateApiFactory();
        var travelerId = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(travelerId, UserRole.Traveler);

        var response = await client.GetAsync(
            "/api/v1/points-of-interest/search?latitude=16.043&longitude=108.222&radiusKm=5&page=1&pageSize=20");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = body.RootElement.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("name").GetString().Should().Be("Cham Museum");
        item.GetProperty("openingHoursKnown").GetBoolean().Should().BeTrue();
        item.TryGetProperty("description", out _).Should().BeFalse();
        item.TryGetProperty("createdByUserId", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Get_WithoutAuthentication_ReturnsUnauthorized()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient(new()
        {
            BaseAddress = new Uri("https://localhost"),
        });

        var response = await client.GetAsync(
            "/api/v1/points-of-interest/search?latitude=16.043&longitude=108.222&radiusKm=5&page=1&pageSize=20");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_WithoutLocation_AllowsTravelerToSearchByName()
    {
        await using var factory = new TripMateApiFactory();
        var travelerId = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(travelerId, UserRole.Traveler);

        var response = await client.GetAsync(
            "/api/v1/points-of-interest/search?query=Cham&page=1&pageSize=20");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("items").EnumerateArray().Single()
            .GetProperty("name").GetString().Should().Be("Cham Museum");
    }

    [Fact]
    public async Task Get_FavoritesOnly_ReturnsOnlyTheSignedInTravelersFavorites()
    {
        await using var factory = new TripMateApiFactory();
        var travelerId = await SeedAsync(factory);
        var otherTravelerId = await factory.WithDbContextAsync(async context =>
        {
            var other = new User
            {
                Email = $"{Guid.NewGuid():N}@example.com",
                FullName = "Other traveler",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime,
            };
            context.Users.Add(other);
            await context.SaveChangesAsync();
            var poiId = context.PointsOfInterest.Single(poi => poi.Name == "Cham Museum").Id;
            context.PoiFavorites.Add(PoiFavorite.Create(other.Id, poiId, SeedTime));
            await context.SaveChangesAsync();
            return other.Id;
        });

        using var travelerClient = factory.CreateAuthenticatedClient(travelerId, UserRole.Traveler);
        var travelerResponse = await travelerClient.GetAsync(
            "/api/v1/points-of-interest/search?favoritesOnly=true&latitude=16.06&longitude=108.22&page=1&pageSize=20");

        travelerResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var body = JsonDocument.Parse(await travelerResponse.Content.ReadAsStringAsync()))
        {
            body.RootElement.GetProperty("items").EnumerateArray().Should().BeEmpty();
            body.RootElement.GetProperty("hiddenFavoriteCount").GetInt32().Should().Be(0);
        }

        using var otherClient = factory.CreateAuthenticatedClient(otherTravelerId, UserRole.Traveler);
        var otherResponse = await otherClient.GetAsync(
            "/api/v1/points-of-interest/search?favoritesOnly=true&latitude=16.06&longitude=108.22&page=1&pageSize=20");

        otherResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var otherBody = JsonDocument.Parse(await otherResponse.Content.ReadAsStringAsync());
        otherBody.RootElement.GetProperty("items").EnumerateArray().Single()
            .GetProperty("name").GetString().Should().Be("Cham Museum");
    }

    [Fact]
    public async Task Get_LocationWithoutRadius_IsAllowedButLatitudeNeedsLongitude()
    {
        // UC-10 draft overflow: a location without radiusKm sorts nearest-first with no distance limit.
        await using var factory = new TripMateApiFactory();
        var travelerId = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(travelerId, UserRole.Traveler);

        var response = await client.GetAsync(
            "/api/v1/points-of-interest/search?latitude=16.06&longitude=108.22&page=1&pageSize=20");
        var latitudeOnly = await client.GetAsync(
            "/api/v1/points-of-interest/search?latitude=16.06&page=1&pageSize=20");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("items").GetArrayLength().Should().BePositive();
        latitudeOnly.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static Task<long> SeedAsync(TripMateApiFactory factory) =>
        factory.WithDbContextAsync(async context =>
        {
            var traveler = new User
            {
                Email = $"{Guid.NewGuid():N}@example.com",
                FullName = "Traveler",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime,
            };
            var category = PoiCategory.Create("Museum", null);
            context.Users.Add(traveler);
            context.PoiCategories.Add(category);
            await context.SaveChangesAsync();

            var poi = PointOfInterest.Create(
                category,
                "Cham Museum",
                16.043m,
                108.222m,
                traveler.Id,
                SeedTime);
            poi.ConfigurePlanningMetadata(
                60_000m,
                "https://example.com/cham-museum",
                SeedTime);
            poi.AddOpeningHour(PoiOpeningHour.Create(
                1,
                new TimeOnly(7, 30),
                new TimeOnly(17, 0),
                false));

            context.PointsOfInterest.Add(poi);
            await context.SaveChangesAsync();
            return traveler.Id;
        });
}