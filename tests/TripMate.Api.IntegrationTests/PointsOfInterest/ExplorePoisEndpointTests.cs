using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public class ExplorePoisEndpointTests
{
    private static readonly DateTimeOffset SeedTime =
        new(2026, 9, 8, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Get_Anonymous_ReturnsOkWithPagedPoiResponseDto()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/pois");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<PagedPoiResponseDto>();
        body.Should().NotBeNull();
        body!.Page.Should().Be(1);
        body.PageSize.Should().Be(20);
        body.TotalCount.Should().Be(1);
        body.TotalPages.Should().Be(1);
        body.Items.Should().ContainSingle(item => item.Id == seed.PoiId && item.Name == "Da Lat Flower Park");
    }

    [Fact]
    public async Task Get_AuthenticatedTraveler_ReturnsSameOkResult()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateAuthenticatedClient(seed.UserId, UserRole.Traveler);

        var response = await client.GetAsync("/api/v1/pois");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<PagedPoiResponseDto>();
        body.Should().NotBeNull();
        body!.TotalCount.Should().Be(1);
        body.Items.Should().ContainSingle(item => item.Id == seed.PoiId);
    }

    [Fact]
    public async Task Get_WithInvalidQueryParams_Returns400ValidationProblemDetailsWithCamelCaseKeys()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            "/api/v1/pois?page=0&pageSize=101&sort=invalid&originLatitude=10&maxDistanceKm=5");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = problem.RootElement.GetProperty("errors");

        errors.TryGetProperty("page", out _).Should().BeTrue();
        errors.TryGetProperty("pageSize", out _).Should().BeTrue();
        errors.TryGetProperty("sort", out _).Should().BeTrue();
        errors.TryGetProperty("originLongitude", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Get_WithZeroMaxDistanceKm_Returns400ValidationProblemDetails()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            "/api/v1/pois?originLatitude=16.0544&originLongitude=108.2022&maxDistanceKm=0");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = problem.RootElement.GetProperty("errors");
        errors.TryGetProperty("maxDistanceKm", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Get_WithNoMatchingPois_Returns200WithEmptyPagedResult()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/pois?search=NonExistentPlace999");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<PagedPoiResponseDto>();
        body.Should().NotBeNull();
        body!.TotalCount.Should().Be(0);
        body.TotalPages.Should().Be(0);
        body.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Get_WhenPersistenceFails_ReturnsSanitized500ProblemDetails()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped<IApplicationDbContext>(_ => throw new InvalidOperationException("Simulated database failure"));
            });
        }).CreateClient();

        var response = await client.GetAsync("/api/v1/pois");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        var responseBody = await response.Content.ReadAsStringAsync();
        using var problem = JsonDocument.Parse(responseBody);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(500);
        problem.RootElement.GetProperty("title").GetString().Should().Be("An unexpected error occurred.");
        responseBody.Should().NotContain("Simulated database failure");
        responseBody.Should().NotContain("InvalidOperationException");
    }

    [Fact]
    public async Task Related_HidesMissingPois_AndReturnsNoUnlinkedItems()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        using var client = factory.CreateClient();
        (await client.GetAsync("/api/v1/pois/999999/related")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await client.GetFromJsonAsync<JsonElement>($"/api/v1/pois/{seed.PoiId}/related");
        body.GetProperty("tours").GetArrayLength().Should().Be(0);
        body.GetProperty("services").GetArrayLength().Should().Be(0);
        body.GetProperty("hasStay").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task PoiFeedback_CountsLegacyStarsButOnlyPublishesApprovedText()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await SeedAsync(factory);
        await factory.WithDbContextAsync(async db =>
        {
            db.Reviews.Add(Review.Create(seed.UserId, "POI", seed.PoiId, 4, SeedTime, null, null, "legacy-private"));
            db.TripReviews.Add(TripReview.CreatePublishedForService(21, seed.UserId, seed.PoiId, 5,
                "Sunny day", "A walk along the shore", null, null, false, "private-profile", null, SeedTime));
            return await db.SaveChangesAsync();
        });
        using var client = factory.CreateClient();
        (await client.GetAsync("/api/v1/pois/999999/reviews")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await client.GetFromJsonAsync<JsonElement>($"/api/v1/pois/{seed.PoiId}/reviews");
        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/pois/{seed.PoiId}");
        var counts = body.GetProperty("counts").EnumerateArray().Select(n => n.GetInt32()).ToArray();
        counts.Should().Equal(0, 0, 0, 1, 1);
        counts.Sum().Should().Be(detail.GetProperty("reviewCount").GetInt32());
        var item = body.GetProperty("recent").EnumerateArray().Single();
        item.GetProperty("content").GetString().Should().Be("A walk along the shore");
        item.GetProperty("author").GetString().Should().Be(TripReview.NeutralDisplayName);
        body.ToString().Should().NotContain("private").And.NotContain("bookingId").And.NotContain("travelerUserId");
    }

    private static Task<SeedResult> SeedAsync(TripMateApiFactory factory) =>
        factory.WithDbContextAsync(async context =>
        {
            var user = new User
            {
                Email = $"{Guid.NewGuid():N}@example.com",
                FullName = "API Test User",
                Role = UserRole.Traveler,
                Status = AccountStatus.Active,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime,
            };
            var category = PoiCategory.Create("Attraction", null);
            context.Users.Add(user);
            context.PoiCategories.Add(category);
            await context.SaveChangesAsync();

            var poi = PointOfInterest.Create(
                category,
                "Da Lat Flower Park",
                11.941755m,
                108.438278m,
                user.Id,
                SeedTime);
            context.PointsOfInterest.Add(poi);
            await context.SaveChangesAsync();

            return new SeedResult(user.Id, category.Id, poi.Id);
        });

    private sealed record SeedResult(long UserId, int CategoryId, long PoiId);
}