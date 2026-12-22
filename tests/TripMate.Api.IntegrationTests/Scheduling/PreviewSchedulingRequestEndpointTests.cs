using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OpenApi;

using Swashbuckle.AspNetCore.Swagger;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Scheduling;

[Collection(nameof(TripMateApiFactory))]
public sealed class PreviewSchedulingRequestEndpointTests
{
    private const string PreviewUrl = "/api/v1/scheduling-requests/preview";

    [Fact]
    public async Task Preview_AsTraveler_Returns200WithTheFeasibilityAndWritesNothing()
    {
        var ranking = new RecordingRankingProvider();
        using var factory = CreateFactory(ranking);
        var (open, wednesdayOnly) = await SeedPlacesAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await client.PostAsJsonAsync(PreviewUrl, Body([open, wednesdayOnly]));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        root.GetProperty("feasible").GetBoolean().Should().BeFalse();
        root.GetProperty("requiredMinutes").ValueKind.Should().Be(JsonValueKind.Null);
        // A place with no opening hours that day is ClosedThatDay, with no closing time to name.
        var blocked = root.GetProperty("blockedPlaces").EnumerateArray().Should().ContainSingle().Subject;
        blocked.GetProperty("poiId").GetInt64().Should().Be(wednesdayOnly);
        blocked.GetProperty("poiName").GetString().Should().Be("Wednesday only");
        blocked.GetProperty("reason").GetString().Should().Be("ClosedThatDay");
        blocked.GetProperty("closesAt").ValueKind.Should().Be(JsonValueKind.Null);
        // UC-10 D5: the days it opens (3 = Wednesday).
        blocked.GetProperty("openDays").EnumerateArray().Select(day => day.GetInt32()).Should().Equal(3);
        var option = root.GetProperty("options").EnumerateArray().Should().ContainSingle().Subject;
        option.GetProperty("kind").GetString().Should().Be("DropPlaces");
        option.GetProperty("startAtUtc").GetDateTimeOffset().Should().Be(new DateTimeOffset(2026, 10, 20, 1, 0, 0, TimeSpan.Zero));
        option.GetProperty("availableMinutes").GetInt32().Should().Be(480);
        option.GetProperty("mandatoryPoiIds").EnumerateArray().Select(id => id.GetInt64()).Should().Equal(open);
        option.GetProperty("droppedPoiIds").EnumerateArray().Select(id => id.GetInt64()).Should().Equal(wednesdayOnly);
        option.GetProperty("allowShorterVisits").GetBoolean().Should().BeFalse();
        option.GetProperty("budgetVnd").GetDecimal().Should().Be(800_000m);
        option.GetProperty("shortenedVisits").GetArrayLength().Should().Be(0);
        option.TryGetProperty("endAtUtc", out _).Should().BeTrue();

        var counts = await factory.WithDbContextAsync(async db => (
            await db.SchedulingRequests.CountAsync(), await db.Itineraries.CountAsync()));
        counts.Should().Be((0, 0));
        ranking.CallCount.Should().Be(0);

        // The ranking is wired and enabled: creating a trip does ask it for the places the system suggests.
        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(Body([open])),
        };
        create.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var created = await client.SendAsync(create);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        ranking.CallCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Preview_WithoutLoggingIn_ReturnsUnauthorized()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(PreviewUrl, Body([1]));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Preview_AsStaff_ReturnsForbidden()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateAuthenticatedClient(7, UserRole.Staff);

        using var response = await client.PostAsJsonAsync(PreviewUrl, Body([1]));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Preview_WithMoreThanSixPlacesOrAShortWindow_ReturnsBadRequestLikeCreation()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var tooMany = await client.PostAsJsonAsync(PreviewUrl, Body([1, 2, 3, 4, 5, 6, 7]));
        using var tooShort = await client.PostAsJsonAsync(PreviewUrl, Body([1], availableMinutes: 59));

        tooMany.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var problem = JsonDocument.Parse(await tooMany.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errors").TryGetProperty("mandatoryPoiIds", out _).Should().BeTrue();
        tooShort.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Preview_TheTwentyFirstCallInAMinute_ReturnsTooManyRequests()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        var statuses = new List<HttpStatusCode>();

        for (var call = 0; call < 21; call++)
        {
            using var response = await client.PostAsJsonAsync(PreviewUrl, Body([]));
            statuses.Add(response.StatusCode);
        }

        statuses.Take(20).Should().OnlyContain(status => status == HttpStatusCode.OK);
        statuses[20].Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Preview_IsDocumentedWithoutAnIdempotencyKey()
    {
        await using var factory = new TripMateApiFactory();
        var document = factory.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
        using var openApi = JsonDocument.Parse(await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_0));

        var operation = openApi.RootElement.GetProperty("paths").GetProperty(PreviewUrl).GetProperty("post");

        operation.TryGetProperty("parameters", out var parameters).Should().BeFalse(
            "the preview needs no Idempotency-Key, but found: " + parameters);
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "422", "429", "503" })
        {
            responses.TryGetProperty(status, out _).Should().BeTrue(status);
        }

        openApi.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("PlanFeasibility")
            .GetProperty("properties").TryGetProperty("blockedPlaces", out _).Should().BeTrue();
    }

    private static TripMateApiFactory CreateFactory(RecordingRankingProvider? ranking = null) =>
        new(
            dateTimeProviderFactory: _ => new FixedDateTimeProvider(),
            configureTestServices: services =>
            {
                if (ranking is null)
                {
                    return;
                }

                services.RemoveAll<PoiRankingOrchestrator>();
                services.AddScoped(provider => new PoiRankingOrchestrator(
                    new PersonalBehaviorFeatureAggregator(provider.GetRequiredService<IApplicationDbContext>()),
                    ranking,
                    new PersonalizationRankingOptions(),
                    providerEnabled: true,
                    NullLogger<PoiRankingOrchestrator>.Instance));
            });

    private static object Body(IReadOnlyCollection<long> mandatoryPoiIds, int availableMinutes = 480) => new
    {
        startAt = "2026-10-20T08:00:00+07:00",
        timeZoneId = "Asia/Ho_Chi_Minh",
        startLatitude = 16.0544m,
        startLongitude = 108.2022m,
        explorationLatitude = 16.0471m,
        explorationLongitude = 108.2068m,
        endPoiId = (long?)null,
        returnToStart = true,
        availableMinutes,
        transportMode = "Motorbike",
        searchRadiusKm = 10m,
        budgetVnd = 800000m,
        mandatoryPoiIds,
        restPreference = "None",
        allowShorterVisits = false,
        lunchBreak = true,
    };

    /// <summary>An open place, a place open on Wednesdays only, a third place for the system to suggest, and a traveler with interests.</summary>
    private static Task<(long Open, long WednesdayOnly)> SeedPlacesAsync(TripMateApiFactory factory) =>
        factory.WithDbContextAsync(async dbContext =>
        {
            var category = PoiCategory.Create("Culture", null);
            var places = new[]
            {
                Place(category, "Cham Museum", 16.0471m, 2),
                Place(category, "Wednesday only", 16.0472m, 3),
                Place(category, "Suggested", 16.0473m, 2),
            };
            dbContext.PointsOfInterest.AddRange(places);
            // The AI ranks only for a traveler with declared interests.
            dbContext.TravelerProfiles.Add(TravelerProfile.Create(42, "[\"unmatched-interest\"]", DateTimeOffset.UtcNow));
            await dbContext.SaveChangesAsync();
            return (places[0].Id, places[1].Id);
        });

    private static PointOfInterest Place(PoiCategory category, string name, decimal latitude, byte openDay)
    {
        var poi = PointOfInterest.Create(
            category, name, latitude, 108.2068m, 1, DateTimeOffset.UtcNow, averageVisitDurationMinutes: 60);
        poi.ConfigurePlanningMetadata(60_000m, "https://example.com/place", DateTimeOffset.UtcNow);
        poi.AddOpeningHour(PoiOpeningHour.Create(openDay, new TimeOnly(7, 0), new TimeOnly(20, 0), false));
        return poi;
    }

    private sealed class FixedDateTimeProvider : IDateTimeProvider
    {
        // The request starts at 08:00 ICT on 2026-10-20; the clock is at 07:00 ICT the same day.
        public DateTimeOffset UtcNow => new(2026, 10, 20, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class RecordingRankingProvider : IPoiRankingProvider
    {
        public int CallCount { get; private set; }

        public Task<Result<PoiRankingResult>> RankAsync(PoiRankingRequest request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(Result.Success(new PoiRankingResult(
                request.Candidates.Select(candidate => new PoiRankingItem(candidate.PoiId, 0.5m, null)).ToArray())));
        }
    }
}