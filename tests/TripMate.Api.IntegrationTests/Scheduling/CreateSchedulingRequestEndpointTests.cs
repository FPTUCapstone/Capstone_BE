using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using FluentAssertions;

using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Shadow;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Scheduling;

[Collection(nameof(TripMateApiFactory))]
public sealed class CreateSchedulingRequestEndpointTests
{
    [Fact]
    public async Task Post_ContentionResult_Returns409WithRetryHint()
    {
        // Mapping coverage only; real SQL deadlocks are tested in CreateSchedulingRequestSqlServerTests.
        using var factory = CreateFactory(services =>
        {
            services.RemoveAll<IRequestHandler<CreateSchedulingRequestCommand, Result<SchedulingResponseDto>>>();
            services.AddScoped<IRequestHandler<CreateSchedulingRequestCommand, Result<SchedulingResponseDto>>,
                ContendedSchedulingHandler>();
        });
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        using var response = await SendValidRequestAsync(client, Guid.NewGuid());
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be("planning.generation_contended");
        problem.RootElement.GetProperty("retryAfterSeconds").GetInt32().Should().Be(1);
    }

    private sealed class ContendedSchedulingHandler
        : IRequestHandler<CreateSchedulingRequestCommand, Result<SchedulingResponseDto>>
    {
        public Task<Result<SchedulingResponseDto>> Handle(CreateSchedulingRequestCommand request,
            CancellationToken cancellationToken) => Task.FromResult(Result.Failure<SchedulingResponseDto>(
                "planning.generation_contended", "Generation is busy. Retry with the same Idempotency-Key.",
                new Dictionary<string, object?> { ["retryAfterSeconds"] = 1 }));
    }

    [Fact]
    public async Task Post_SameKeyAndPayload_ReplaysTheOriginalItinerary()
    {
        using var factory = CreateFactory();
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        var idempotencyKey = Guid.NewGuid();

        using var first = await SendValidRequestAsync(client, idempotencyKey);
        var countsAfterFirst = await ReadSchedulingCountsAsync(factory);
        using var replay = await SendValidRequestAsync(client, idempotencyKey);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        var serializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        serializerOptions.Converters.Add(new JsonStringEnumConverter());
        var firstPayload = await first.Content.ReadFromJsonAsync<SchedulingResponseDto>(serializerOptions);
        var replayPayload = await replay.Content.ReadFromJsonAsync<SchedulingResponseDto>(serializerOptions);
        replayPayload.Should().BeEquivalentTo(firstPayload, options => options.WithStrictOrdering());
        replayPayload!.SchedulingRequestId.Should().Be(firstPayload!.SchedulingRequestId);
        replayPayload!.ItineraryId.Should().Be(firstPayload!.ItineraryId);
        (await ReadSchedulingCountsAsync(factory)).Should().Be(countsAfterFirst);
    }

    [Fact]
    public async Task Post_WithStartLocationName_PersistsNameAndBoundaryLegs_AndReplaysIdentically()
    {
        using var factory = CreateFactory();
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        var idempotencyKey = Guid.NewGuid();

        using var firstRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(CreateRequestBody(startLocationName: "  Chợ Cồn  ")),
        };
        firstRequest.Headers.Add("Idempotency-Key", idempotencyKey.ToString());
        using var first = await client.SendAsync(firstRequest);

        using var replayRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(CreateRequestBody(startLocationName: "Chợ Cồn")),
        };
        replayRequest.Headers.Add("Idempotency-Key", idempotencyKey.ToString());
        using var replay = await client.SendAsync(replayRequest);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        var serializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        serializerOptions.Converters.Add(new JsonStringEnumConverter());
        var firstPayload = await first.Content.ReadFromJsonAsync<SchedulingResponseDto>(serializerOptions);
        var replayPayload = await replay.Content.ReadFromJsonAsync<SchedulingResponseDto>(serializerOptions);

        firstPayload!.InitialLeg.Should().NotBeNull();
        firstPayload.ReturnLeg.Should().NotBeNull();
        firstPayload.InitialLeg!.TransportMode.Should().Be(TransportMode.Motorbike);
        firstPayload.ReturnLeg!.TransportMode.Should().Be(TransportMode.Motorbike);
        replayPayload.Should().BeEquivalentTo(firstPayload, options => options.WithStrictOrdering());

        var persistedRequest = await factory.WithDbContextAsync(db => db.SchedulingRequests.SingleAsync());
        persistedRequest.StartLocationName.Should().Be("Chợ Cồn");
        var persistedItinerary = await factory.WithDbContextAsync(db => db.Itineraries.SingleAsync());
        persistedItinerary.InitialTravelDurationMinutes.Should().Be(firstPayload.InitialLeg.DurationMinutes);
        persistedItinerary.ReturnTravelDurationMinutes.Should().Be(firstPayload.ReturnLeg.DurationMinutes);

        // Changing startLocationName with the same Idempotency-Key must conflict (409)
        using var mismatchRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(CreateRequestBody(startLocationName: "Cầu Rồng")),
        };
        mismatchRequest.Headers.Add("Idempotency-Key", idempotencyKey.ToString());
        using var mismatch = await client.SendAsync(mismatchRequest);
        mismatch.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Post_SameKeyWithDifferentPayload_ReturnsConflictWithoutNewRows()
    {
        using var factory = CreateFactory();
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        var idempotencyKey = Guid.NewGuid();

        using var first = await SendValidRequestAsync(client, idempotencyKey);
        var countsAfterFirst = await ReadSchedulingCountsAsync(factory);
        using var mismatch = await SendValidRequestAsync(client, idempotencyKey, availableMinutes: 420);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        mismatch.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using JsonDocument problem = JsonDocument.Parse(await mismatch.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString()
            .Should().Be(SchedulingErrorCodes.IdempotencyKeyPayloadMismatch);
        (await ReadSchedulingCountsAsync(factory)).Should().Be(countsAfterFirst);
    }

    [Fact]
    public async Task Post_WithoutStartLocationNameAndWithWhitespace_ShareSameLegacyRequestHash()
    {
        using var factory = CreateFactory();
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        var idempotencyKey = Guid.NewGuid();

        using var first = await SendValidRequestAsync(client, idempotencyKey);
        using var replayWhitespace = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(CreateRequestBody(startLocationName: "   ")),
        };
        replayWhitespace.Headers.Add("Idempotency-Key", idempotencyKey.ToString());
        using var replay = await client.SendAsync(replayWhitespace);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        var persisted = await factory.WithDbContextAsync(db => db.SchedulingRequests.SingleAsync());
        persisted.StartLocationName.Should().BeNull();
    }

    [Fact]
    public async Task Post_WithStartLocationNameKeyOmitted_ReplaysTheLegacyRequest()
    {
        using var factory = CreateFactory();
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        var idempotencyKey = Guid.NewGuid();

        using var first = await SendValidRequestAsync(client, idempotencyKey);
        // A legacy client: the key is absent from the JSON, not sent as null.
        var legacyBody = JsonSerializer.SerializeToNode(CreateRequestBody())!.AsObject();
        legacyBody.Remove("startLocationName");
        using var legacyRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(legacyBody),
        };
        legacyRequest.Headers.Add("Idempotency-Key", idempotencyKey.ToString());
        using var replay = await client.SendAsync(legacyRequest);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        (await factory.WithDbContextAsync(db => db.SchedulingRequests.CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task Post_WithFlexibilityChoices_PersistsThemAndRejectsTheSameKeyWithoutThem()
    {
        using var factory = CreateFactory();
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        var idempotencyKey = Guid.NewGuid();
        var body = JsonSerializer.SerializeToNode(CreateRequestBody())!.AsObject();
        body["allowShorterVisits"] = true;
        body["lunchBreak"] = true;
        using var firstRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(body),
        };
        firstRequest.Headers.Add("Idempotency-Key", idempotencyKey.ToString());

        using var first = await client.SendAsync(firstRequest);
        // The same key without the two fields is a different request.
        using var mismatch = await SendValidRequestAsync(client, idempotencyKey);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        mismatch.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var persisted = await factory.WithDbContextAsync(db => db.SchedulingRequests.SingleAsync());
        persisted.AllowShorterVisits.Should().BeTrue();
        persisted.LunchBreak.Should().BeTrue();
    }

    [Fact]
    public async Task Get_AfterCreateWithStartLocationName_ExposesBoundaryLegsAndLocationNames()
    {
        using var factory = CreateFactory();
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        using var created = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(CreateRequestBody(startLocationName: "Chợ Cồn")),
            Headers = { { "Idempotency-Key", Guid.NewGuid().ToString() } },
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var itineraryId = createdJson.RootElement.GetProperty("itineraryId").GetInt64();

        using var response = await client.GetAsync($"/api/v1/itineraries/{itineraryId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        root.GetProperty("initialLeg").GetProperty("durationMinutes").GetInt32().Should().BeGreaterThanOrEqualTo(0);
        root.GetProperty("initialLeg").GetProperty("transportMode").GetString().Should().Be("Motorbike");
        root.GetProperty("returnLeg").GetProperty("transportMode").GetString().Should().Be("Motorbike");
        root.GetProperty("startLocation").GetProperty("name").GetString().Should().Be("Chợ Cồn");
        // returnToStart = true, so the end carries the start's name.
        root.GetProperty("endLocation").GetProperty("name").GetString().Should().Be("Chợ Cồn");
        // The Approach Leg lives on initialLeg only; the first stop keeps its "from previous" fields empty.
        var first = root.GetProperty("items")[0];
        first.GetProperty("travelDurationFromPreviousMinutes").ValueKind.Should().Be(JsonValueKind.Null);
        first.GetProperty("travelDistanceFromPreviousMeters").ValueKind.Should().Be(JsonValueKind.Null);
        first.GetProperty("transportModeFromPrevious").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Post_DifferentKeyWithSamePayload_CreatesIndependentOperations()
    {
        using var factory = CreateFactory(services =>
        {
            services.RemoveAll<IGenerateRateLimiter>();
            services.AddSingleton<IGenerateRateLimiter, AllowAllGenerateRateLimiter>();
        });
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var first = await SendValidRequestAsync(client, Guid.NewGuid());
        using var second = await SendValidRequestAsync(client, Guid.NewGuid());

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created);
        var serializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        serializerOptions.Converters.Add(new JsonStringEnumConverter());
        var firstPayload = await first.Content.ReadFromJsonAsync<SchedulingResponseDto>(serializerOptions);
        var secondPayload = await second.Content.ReadFromJsonAsync<SchedulingResponseDto>(serializerOptions);
        secondPayload!.SchedulingRequestId.Should().NotBe(firstPayload!.SchedulingRequestId);
        secondPayload.ItineraryId.Should().NotBe(firstPayload.ItineraryId);
        (await ReadSchedulingCountsAsync(factory)).SchedulingRequests.Should().Be(2);
    }

    [Fact]
    public async Task Post_WithoutIdempotencyKey_ReturnsBadRequest()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await client.PostAsJsonAsync(
            "/api/v1/scheduling-requests",
            CreateRequestBody());

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Post_WithoutMandatoryPoiIds_CreatesAnItinerary()
    {
        using var factory = CreateFactory();
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(new
            {
                startAt = "2026-10-20T08:00:00+07:00",
                timeZoneId = "Asia/Ho_Chi_Minh",
                startLatitude = 16.0544m,
                startLongitude = 108.2022m,
                explorationLatitude = 16.0471m,
                explorationLongitude = 108.2068m,
                endPoiId = (long?)null,
                returnToStart = true,
                availableMinutes = 480,
                transportMode = "Motorbike",
                searchRadiusKm = 10m,
                budgetVnd = 800000m,
                restPreference = "None",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Post_AsUnauthenticatedCaller_ReturnsUnauthorized()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(CreateRequestBody()),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>ADR-002 (G2): the shipped CSP configuration tells clients how the schedule was produced.</summary>
    [Fact]
    public async Task Post_ReturnsTheScheduleProvenance()
    {
        using var factory = CreateFactory();
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await SendValidRequestAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using JsonDocument payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var provenance = payload.RootElement.GetProperty("provenance");
        provenance.GetProperty("solverOutcome").GetString().Should().Be(SchedulingSolverOutcomes.Csp);
        provenance.GetProperty("solverKind").GetString().Should().Be(SchedulingSolverKinds.Csp);
        provenance.GetProperty("objectiveMode").GetString().Should().Be("WeightedUtility", "ADR-002 §8: the shipped objective");
        provenance.GetProperty("searchCompleted").GetBoolean().Should().BeTrue();
        provenance.GetProperty("timeOfDayRefined").GetBoolean().Should().BeFalse();
    }

    /// <summary>
    /// ADR-002 (G2): a CSP timeout without a heuristic plan is retryable, not a request the traveler must change.
    /// </summary>
    [Fact]
    public async Task Post_WhenTheCspTimesOutWithoutAPlan_ReturnsRetryableServiceUnavailable()
    {
        using var factory = CreateFactory(services =>
        {
            services.RemoveAll<SchedulingGenerationOptions>();
            services.AddSingleton(new SchedulingGenerationOptions
            {
                SolverMode = SchedulingSolverMode.Csp,
                Csp = new CspOptions { TimeLimitMilliseconds = 0 },
            });
        });
        await SeedSelectablePoiAsync(factory);
        var museumId = await factory.WithDbContextAsync(dbContext => dbContext.PointsOfInterest.Select(poi => poi.Id).SingleAsync());
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(new
            {
                startAt = "2026-10-20T08:00:00+07:00",
                timeZoneId = "Asia/Ho_Chi_Minh",
                startLatitude = 16.0544m,
                startLongitude = 108.2022m,
                explorationLatitude = 16.0471m,
                explorationLongitude = 108.2068m,
                endPoiId = (long?)null,
                returnToStart = true,
                availableMinutes = 60,
                transportMode = "Motorbike",
                searchRadiusKm = 10m,
                budgetVnd = 800000m,
                mandatoryPoiIds = new[] { museumId },
                restPreference = "None",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(SchedulingErrorCodes.GenerationTimedOut);
    }

    [Fact]
    public async Task Post_WhenRoutingProviderTimesOut_ReturnsSafeServiceUnavailableWithoutPartialRows()
    {
        using var factory = CreateFactory(services =>
        {
            services.RemoveAll<IRouteDurationProvider>();
            services.AddSingleton<IRouteDurationProvider>(new TimedOutRouteDurationProvider());
        });
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await SendValidRequestAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        string responseBody = await response.Content.ReadAsStringAsync();
        using JsonDocument problem = JsonDocument.Parse(responseBody);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(503);
        problem.RootElement.GetProperty("errorCode").GetString()
            .Should().Be(SchedulingErrorCodes.RoutingProviderUnavailable);
        problem.RootElement.GetProperty("title").GetString()
            .Should().Be("Dịch vụ chỉ đường đang tạm thời không khả dụng. Vui lòng thử lại sau.");
        responseBody.Should().NotContain("sensitive transport detail");
        responseBody.ToLowerInvariant().Should().NotContain("stacktrace");
        responseBody.ToLowerInvariant().Should().NotContain("api_key");

        var rowCounts = await factory.WithDbContextAsync(async dbContext => new
        {
            SchedulingRequests = await dbContext.SchedulingRequests.CountAsync(),
            Itineraries = await dbContext.Itineraries.CountAsync(),
            ItineraryItems = await dbContext.ItineraryItems.CountAsync(),
        });
        rowCounts.SchedulingRequests.Should().Be(1);
        rowCounts.Itineraries.Should().Be(0);
        rowCounts.ItineraryItems.Should().Be(0);
    }

    [Fact]
    public async Task Post_WhenRateLimiterUnavailable_Returns503WithoutPartialRows()
    {
        using var factory = CreateFactory(services =>
        {
            services.RemoveAll<IGenerateRateLimiter>();
            services.AddSingleton<IGenerateRateLimiter>(new FixedDecisionGenerateRateLimiter(
                new GenerateRateLimitDecision(
                    Allowed: false,
                    ErrorCode: SchedulingErrorCodes.GenerationRateLimiterUnavailable)));
        });
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await SendValidRequestAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Headers.Should().NotContainKey("Retry-After");
        string responseBody = await response.Content.ReadAsStringAsync();
        using JsonDocument problem = JsonDocument.Parse(responseBody);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(503);
        problem.RootElement.GetProperty("errorCode").GetString()
            .Should().Be(SchedulingErrorCodes.GenerationRateLimiterUnavailable);
        problem.RootElement.GetProperty("title").GetString()
            .Should().Be("Itinerary generation is temporarily unavailable. Please try again.");

        var rowCounts = await factory.WithDbContextAsync(async dbContext => new
        {
            SchedulingRequests = await dbContext.SchedulingRequests.CountAsync(),
            Itineraries = await dbContext.Itineraries.CountAsync(),
            ItineraryItems = await dbContext.ItineraryItems.CountAsync(),
        });
        rowCounts.SchedulingRequests.Should().Be(0);
        rowCounts.Itineraries.Should().Be(0);
        rowCounts.ItineraryItems.Should().Be(0);
    }

    [Theory]
    [InlineData(SchedulingErrorCodes.GenerationRateLimited, 45)]
    [InlineData(SchedulingErrorCodes.GenerationCooldown, 15)]
    public async Task Post_WhenHealthyRateLimitRejects_Returns429WithRetryAfterHeader(
        string errorCode,
        int retryAfterSeconds)
    {
        using var factory = CreateFactory(services =>
        {
            services.RemoveAll<IGenerateRateLimiter>();
            services.AddSingleton<IGenerateRateLimiter>(new FixedDecisionGenerateRateLimiter(
                new GenerateRateLimitDecision(
                    Allowed: false,
                    ErrorCode: errorCode,
                    RetryAfterSeconds: retryAfterSeconds)));
        });
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await SendValidRequestAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Headers.TryGetValues("Retry-After", out var retryAfterValues).Should().BeTrue();
        retryAfterValues!.Should().ContainSingle().Which.Should().Be(retryAfterSeconds.ToString());
        string responseBody = await response.Content.ReadAsStringAsync();
        using JsonDocument problem = JsonDocument.Parse(responseBody);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(429);
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(errorCode);
        var rowCounts = await ReadSchedulingCountsAsync(factory);
        rowCounts.SchedulingRequests.Should().Be(0);
        rowCounts.Itineraries.Should().Be(0);
        rowCounts.ItineraryItems.Should().Be(0);
    }

    [Fact]
    public async Task Post_WhenCspModeIsWeightedUtility_CreatesItinerarySuccessfully()
    {
        using var factory = CreateFactory(configureTestServices: services =>
        {
            services.RemoveAll<SchedulingGenerationOptions>();
            services.AddSingleton(new SchedulingGenerationOptions
            {
                SolverMode = SchedulingSolverMode.Csp,
                Csp = new CspOptions
                {
                    Mode = ObjectiveMode.WeightedUtility,
                },
            });
        });
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await SendValidRequestAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var serializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        serializerOptions.Converters.Add(new JsonStringEnumConverter());
        var payload = await response.Content.ReadFromJsonAsync<SchedulingResponseDto>(serializerOptions);
        payload.Should().NotBeNull();
        payload!.ItineraryId.Should().BeGreaterThan(0);
        payload.SchedulingRequestId.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Post_WhenShadowModeEnabled_ProcessesPrimaryRequestAndInvokesShadowRunner()
    {
        var shadowCaptured = new TaskCompletionSource<ShadowWorkItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mockShadowRunner = new CapturingShadowRunner(shadowCaptured);

        using var factory = CreateFactory(configureTestServices: services =>
        {
            // ADR-002 §8: shadow runs WeightedUtility only beside a Lexicographic primary, which is no longer shipped.
            services.Configure<SchedulingGenerationOptions>(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Csp:Mode"] = "Lexicographic" })
                .Build());
            services.RemoveAll<IShadowSchedulingRunner>();
            services.AddSingleton<IShadowSchedulingRunner>(mockShadowRunner);
            services.RemoveAll<Microsoft.Extensions.Options.IOptions<ShadowOptions>>();
            services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new ShadowOptions
            {
                Enabled = true,
                SampleRate = 1.0,
                TimeoutMs = 5000,
            }));
        });
        await SeedSelectablePoiAsync(factory);
        using var client = factory.CreateAuthenticatedClient(42, UserRole.Traveler);

        using var response = await SendValidRequestAsync(client, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var completed = await Task.WhenAny(shadowCaptured.Task, Task.Delay(3000));
        completed.Should().Be(shadowCaptured.Task);
        var workItem = await shadowCaptured.Task;
        workItem.Should().NotBeNull();
        workItem.PrimaryPlan.Should().NotBeNull();
    }

    private static TripMateApiFactory CreateFactory(
        Action<IServiceCollection>? configureTestServices = null) =>
        new(
            dateTimeProviderFactory: _ => new FixedDateTimeProvider(),
            configureTestServices: configureTestServices);

    private static async Task<HttpResponseMessage> SendValidRequestAsync(
        HttpClient client,
        Guid idempotencyKey,
        int availableMinutes = 480)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/scheduling-requests")
        {
            Content = JsonContent.Create(CreateRequestBody(availableMinutes)),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey.ToString());
        return await client.SendAsync(request);
    }

    private static object CreateRequestBody(int availableMinutes = 480, string? startLocationName = null) => new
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
        mandatoryPoiIds = Array.Empty<long>(),
        restPreference = "None",
        startLocationName,
    };

    private static Task<(int SchedulingRequests, int Itineraries, int ItineraryItems)>
        ReadSchedulingCountsAsync(TripMateApiFactory factory) =>
        factory.WithDbContextAsync(async dbContext => (
            await dbContext.SchedulingRequests.CountAsync(),
            await dbContext.Itineraries.CountAsync(),
            await dbContext.ItineraryItems.CountAsync()));

    private static async Task SeedSelectablePoiAsync(TripMateApiFactory factory)
    {
        await factory.WithDbContextAsync(async dbContext =>
        {
            var category = PoiCategory.Create("Culture", null);
            var poi = PointOfInterest.Create(
                category,
                "Cham Museum",
                16.0471m,
                108.2068m,
                1,
                DateTimeOffset.UtcNow,
                averageVisitDurationMinutes: 60);
            poi.ConfigurePlanningMetadata(60_000m, "https://example.com/cham", DateTimeOffset.UtcNow);
            poi.AddOpeningHour(PoiOpeningHour.Create(2, new TimeOnly(7, 0), new TimeOnly(20, 0), false));
            dbContext.PointsOfInterest.Add(poi);
            await dbContext.SaveChangesAsync();
            return true;
        });
    }

    private sealed class FixedDateTimeProvider : IDateTimeProvider
    {
        // Every request fixture starts at 08:00 ICT. Keep the validation clock at
        // 07:00 ICT so this class remains stable regardless of CI execution date.
        public DateTimeOffset UtcNow => new(2026, 10, 20, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class TimedOutRouteDurationProvider : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken) =>
            Task.FromException<RouteDurationMatrix>(new RouteDurationProviderException(
                "Mapbox",
                RouteDurationProviderFailureKind.Timeout,
                "safe provider failure",
                new TaskCanceledException("sensitive transport detail")));
    }

    private sealed class AllowAllGenerateRateLimiter : IGenerateRateLimiter
    {
        public ValueTask<GenerateRateLimitDecision> TryAcquireAsync(
            long userId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new GenerateRateLimitDecision(true));
    }

    private sealed class FixedDecisionGenerateRateLimiter(GenerateRateLimitDecision decision)
        : IGenerateRateLimiter
    {
        public ValueTask<GenerateRateLimitDecision> TryAcquireAsync(
            long userId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(decision);
    }

    private sealed class CapturingShadowRunner(TaskCompletionSource<ShadowWorkItem> captured) : IShadowSchedulingRunner
    {
        public void Enqueue(ShadowWorkItem item)
        {
            captured.TrySetResult(item);
        }
    }
}