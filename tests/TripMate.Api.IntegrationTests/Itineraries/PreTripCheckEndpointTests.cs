using System.Net;
using System.Text.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Application.Features.Itineraries.PreTripCheck;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Itineraries;

/// <summary>HTTP contract of <c>GET /api/v1/itineraries/{id}/pre-trip-check</c> (TM-234 spec §7.1).</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class PreTripCheckEndpointTests
{
    [Fact]
    public async Task PreTripCheck_WithoutAuthentication_ReturnsUnauthorized()
    {
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/itineraries/1/pre-trip-check");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PreTripCheck_Owner_ReceivesClosureRisksWhileTheFeatureFlagIsOff()
    {
        await using var factory = new TripMateApiFactory();
        var (itineraryId, itemId) = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);

        using var response = await client.GetAsync($"/api/v1/itineraries/{itineraryId}/pre-trip-check");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        root.GetProperty("itineraryId").GetInt64().Should().Be(itineraryId);
        root.GetProperty("timeZoneId").GetString().Should().Be(PreTripRiskRules.TimeZoneId);
        // The flag is off by default (spec P10, acceptance 8): no weather, closures still checked.
        root.GetProperty("weatherAvailable").GetBoolean().Should().BeFalse();
        root.GetProperty("tips").GetArrayLength().Should().Be(0);
        var stop = root.GetProperty("stops").EnumerateArray().Single();
        stop.GetProperty("itineraryItemId").GetInt64().Should().Be(itemId);
        stop.GetProperty("name").GetString().Should().Be("Closed Museum");
        var risk = stop.GetProperty("risks").EnumerateArray().Single();
        risk.GetProperty("code").GetString().Should().Be(PreTripRiskRules.PoiInactiveCode);
        risk.GetProperty("severity").GetString().Should().Be(PreTripRiskRules.WarningSeverity);
        risk.GetProperty("text").GetString().Should().Be(PreTripRiskRules.PoiInactiveText);
    }

    [Fact]
    public async Task PreTripCheck_OtherTraveler_ReturnsForbidden()
    {
        await using var factory = new TripMateApiFactory();
        var (itineraryId, _) = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(2, UserRole.Traveler);

        using var response = await client.GetAsync($"/api/v1/itineraries/{itineraryId}/pre-trip-check");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Suggestions_IndoorOnlyWithFood_ReturnsBadRequest()
    {
        await using var factory = new TripMateApiFactory();
        var (itineraryId, itemId) = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);

        using var response = await client.GetAsync(
            $"/api/v1/itineraries/{itineraryId}/suggestions?kind=Food&afterItemId={itemId}&indoorOnly=true");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("IndoorOnly");
    }

    [Fact]
    public async Task Suggestions_ForAManualItinerary_ReturnsUnprocessableInsteadOfServerError()
    {
        await using var factory = new TripMateApiFactory();
        var (itineraryId, itemId) = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(1, UserRole.Traveler);

        // A manual itinerary has no scheduling request, so it can neither be evaluated nor adjusted (TM-234 §9).
        using var response = await client.GetAsync(
            $"/api/v1/itineraries/{itineraryId}/suggestions?kind=Replace&replaceItemId={itemId}&indoorOnly=true");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain(ItineraryErrorCodes.InvalidState);
    }

    private static async Task<(long ItineraryId, long ItemId)> SeedAsync(TripMateApiFactory factory)
    {
        return await factory.WithDbContextAsync(async context =>
        {
            var now = DateTimeOffset.UtcNow;
            context.Users.Add(new User
            {
                Id = 1,
                Email = "pre-trip-owner@example.com",
                FullName = "Pre-trip Owner",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            });
            var category = PoiCategory.Create("Museum", null);
            context.PoiCategories.Add(category);
            await context.SaveChangesAsync();
            var poi = PointOfInterest.Create(category, "Closed Museum", 16.0544m, 108.2022m, 1, now);
            poi.TryDeactivate(now);
            context.PointsOfInterest.Add(poi);
            await context.SaveChangesAsync();
            var itinerary = Itinerary.CreateManual(1, "Tomorrow", Itinerary.ActiveStatus, now);
            var tomorrow = now.AddDays(1);
            itinerary.AddItem(ItineraryItem.CreateVisit(1, poi.Id, tomorrow, tomorrow.AddHours(1), false, 0m, null));
            context.Itineraries.Add(itinerary);
            await context.SaveChangesAsync();
            return (itinerary.Id, itinerary.Items.Single().Id);
        });
    }
}