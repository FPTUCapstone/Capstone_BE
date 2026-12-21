using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Tours.Search;
using TripMate.Application.Features.Tours.SemanticSearch;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Api.IntegrationTests.Tours;

[Collection(nameof(TripMateApiFactory))]
public sealed class SearchToursEndpointTests
{
    [Fact]
    public async Task Search_AsGuest_ReturnsDirectContractAndNoStore()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/tours");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl.Should().NotBeNull();
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        root.TryGetProperty("data", out _).Should().BeFalse();
        root.TryGetProperty("success", out _).Should().BeFalse();
        root.GetProperty("page").GetInt32().Should().Be(1);
        root.GetProperty("pageSize").GetInt32().Should().Be(20);
        root.GetProperty("totalCount").GetInt64().Should().Be(0);
        root.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("page=", "page")]
    [InlineData("page=abc", "page")]
    [InlineData("bookableOnly=invalid", "bookableOnly")]
    [InlineData("bookableOnly=true&bookableOnly=false", "bookableOnly")]
    [InlineData("departureDate=2026-09-20T00%3A00%3A00Z", "departureDate")]
    [InlineData("minPrice=1.5", "minPrice")]
    [InlineData("page=1&page=2", "page")]
    [InlineData("pageSize=%20", "pageSize")]
    [InlineData("sort=price", "sort")]
    [InlineData("keyword=Hue&Keyword=DaNang", "keyword")]
    [InlineData("departureDate=2026-09-20&startDate=2026-09-20", "departureDate")]
    public async Task Search_InvalidRawQuery_ReturnsFieldLevelProblemDetails(
        string rawQuery,
        string expectedField)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/v1/tours?{rawQuery}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errors").TryGetProperty(expectedField, out _)
            .Should().BeTrue();
    }

    [Fact]
    public async Task Search_PublicLexicalContract_AcceptsAllCanonicalCriteria()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            "/api/v1/tours?keyword=Hue&destination=Hue&startDate=2026-09-20"
            + "&endDate=2026-09-21&minPrice=0&maxPrice=9999999999"
            + "&durationDays=2&minimumRating=4.5&sort=rating&page=1&pageSize=20&bookableOnly=true");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
    }

    [Theory]
    [InlineData("minPrice=2&maxPrice=1", "maxPrice")]
    [InlineData("startDate=2026-09-21&endDate=2026-09-20", "endDate")]
    [InlineData("minimumRating=5.1", "minimumRating")]
    [InlineData("sort=unknown", "sort")]
    public async Task Search_InvalidPublicCriteria_ReturnsValidationProblem(
        string rawQuery,
        string expectedField)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/v1/tours?{rawQuery}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errors").TryGetProperty(expectedField, out _)
            .Should().BeTrue();
    }

    [Fact]
    public async Task Search_SemanticallyInvalidQuery_UsesCamelCaseValidationKey()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/tours?pageSize=101");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errors").TryGetProperty("pageSize", out _)
            .Should().BeTrue();
    }

    [Theory]
    [InlineData("departureDate=&minPrice=&maxPrice=")]
    [InlineData("destination=%20%20%20")]
    public async Task Search_EmptyOptionalCriteria_AreTreatedAsAbsent(string rawQuery)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/v1/tours?{rawQuery}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("minPrice=%2B1", "minPrice")]
    [InlineData("maxPrice=-1", "maxPrice")]
    [InlineData("page=%2B1", "page")]
    [InlineData("Page=1", "page")]
    [InlineData("page=1&Page=2", "page")]
    public async Task Search_NonCanonicalNumericQuery_IsRejected(
        string rawQuery,
        string expectedField)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/v1/tours?{rawQuery}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errors").TryGetProperty(expectedField, out _)
            .Should().BeTrue();
    }

    [Fact]
    public async Task Search_WithInvalidBearerToken_RemainsPublic()
    {
        await using var factory = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            "not-a-jwt");

        using var response = await client.GetAsync("/api/v1/tours");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_WhenSqlProviderFails_ReturnsGlobalSystemError()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var interceptor = new ThrowingAvailabilityQueryInterceptor();
        await using var factory = new TripMateApiFactory(
            sqlServerConnectionString: database.ConnectionString,
            dbInterceptor: interceptor);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/tours");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        interceptor.FailureCount.Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Search_EndToEnd_UsesRealSqlDataAndPreservesBigIntIdsAsStrings()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await database.ExecuteNonQueryAsync("""
            SET IDENTITY_INSERT dbo.Users ON;
            INSERT INTO dbo.Users (user_id, role, email, full_name, status)
            VALUES (301, 'TourOperator', N'endpoint@example.test', N'Endpoint operator', 'Active');
            SET IDENTITY_INSERT dbo.Users OFF;

            INSERT INTO dbo.OperatorProfiles
                (user_id, company_name, tax_code, business_license_no, approval_status)
            VALUES (301, N'Endpoint Travel', N'TAX-301', N'LIC-301', 'Approved');

            SET IDENTITY_INSERT commerce.Tours ON;
            INSERT INTO commerce.Tours
                (tour_id, operator_user_id, title, destination, base_price,
                 duration_days, status, published_at)
            VALUES
                (9007199254740995, 301, N'Hoi An public tour', N'Hội An', 800000, 2,
                 'Approved', '2020-01-01T00:00:00');
            SET IDENTITY_INSERT commerce.Tours OFF;

            INSERT INTO catalog.Destinations (name) VALUES (N'Hội An'), (N'Đà Nẵng');
            INSERT INTO commerce.TourDestinations (tour_id, destination_id, sequence_no)
            SELECT 9007199254740995, destination_id,
                CASE WHEN name = N'Đà Nẵng' THEN 1 ELSE 2 END
            FROM catalog.Destinations;

            SET IDENTITY_INSERT commerce.TourSchedules ON;
            INSERT INTO commerce.TourSchedules
                (schedule_id, tour_id, start_datetime, end_datetime,
                 total_capacity, reserved_capacity, status)
            VALUES
                (9007199254740997, 9007199254740995,
                 '2090-01-01T17:00:00', '2090-01-03T17:00:00', 15, 4, 'Scheduled');
            SET IDENTITY_INSERT commerce.TourSchedules OFF;

            INSERT INTO commerce.TourMedia
                (tour_id, cloudinary_public_id, delivery_url, sort_order,
                 is_primary, lifecycle_status, alt_text)
            VALUES
                (9007199254740995, N'tm208/endpoint-cover',
                 N'https://res.cloudinary.com/test/image/upload/endpoint-cover.jpg',
                 1, 1, 'Active', N'Endpoint cover');
            """);
        await using var factory = new TripMateApiFactory(
            sqlServerConnectionString: database.ConnectionString);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            "/api/v1/tours?destination=H%E1%BB%99i%20An&departureDate=2090-01-02"
            + "&minPrice=800000&maxPrice=800000");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = body.RootElement.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("tourId").GetString().Should().Be("9007199254740995");
        item.GetProperty("destinations").EnumerateArray()
            .Select(value => value.GetString()).Should().Equal("Đà Nẵng", "Hội An");
        item.GetProperty("representativeScheduleId").GetString()
            .Should().Be("9007199254740997");
        item.GetProperty("departureAtUtc").GetString().Should().EndWith("Z");
        item.GetProperty("remainingSlots").GetInt32().Should().Be(11);
        item.GetProperty("thumbnailUrl").GetString().Should().Be(
            "https://res.cloudinary.com/test/image/upload/endpoint-cover.jpg");
        item.GetProperty("aggregateRating").ValueKind.Should().Be(JsonValueKind.Null);
        body.RootElement.GetProperty("asOfUtc").GetString().Should().EndWith("Z");

        await database.ExecuteNonQueryAsync("""
            UPDATE commerce.TourMedia
            SET lifecycle_status = 'Deleted', is_primary = 0,
                deleted_at = SYSUTCDATETIME()
            WHERE tour_id = 9007199254740995;
            """);
        using var withoutPrimary = await client.GetAsync("/api/v1/tours");
        withoutPrimary.StatusCode.Should().Be(HttpStatusCode.OK);
        using var withoutPrimaryBody = JsonDocument.Parse(
            await withoutPrimary.Content.ReadAsStringAsync());
        withoutPrimaryBody.RootElement.GetProperty("items").EnumerateArray()
            .Single().GetProperty("thumbnailUrl").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Search_WithProductionHybridEnabled_ReturnsSemanticHitsAndFallsBackGracefullyOnOutage()
    {
        var provider = new ToggleableSemanticProvider();
        await using var factory = new TripMateApiFactory(configureTestServices: services =>
        {
            services.RemoveAll<ITourSemanticSearchProvider>();
            services.AddSingleton<ITourSemanticSearchProvider>(provider);
        });

        long semanticTourId;
        long lexicalTourId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var now = DateTimeOffset.UtcNow.AddMinutes(-5);
            var opUser = new User { Email = "hybrid-op@tripmate.test", FullName = "Hybrid Op", Role = UserRole.TourOperator, Status = AccountStatus.Active };
            var opProfile = new OperatorProfile { User = opUser, CompanyName = "Biển Xanh", ApprovalStatus = OperatorApprovalStatus.Approved };
            var policy = CancellationPolicyTemplate.Create("Standard", "Desc", now, [CancellationPolicyTemplateRule.Create(3, 50m)]);
            var daNang = CreateDestination(1, "Đà Nẵng");
            var saPa = CreateDestination(2, "Sa Pa");
            db.Users.Add(opUser);
            db.OperatorProfiles.Add(opProfile);
            db.CancellationPolicyTemplates.Add(policy);
            db.Destinations.AddRange(daNang, saPa);
            await db.SaveChangesAsync(CancellationToken.None);

            var semanticTour = Tour.CreateDraft(opUser.Id, null, "Hành trình Miền Trung", "Lên cáp treo Bà Nà nghỉ dưỡng", 1_500_000m, 2, [daNang.Id], "Đà Nẵng", policy,
                [TourItineraryItem.Create(1, 1, 10, new TimeOnly(8, 30), 120, null)],
                [TourSchedule.Create(now.AddDays(5), now.AddDays(7), "Gate", 10, now)], now);
            semanticTour.SubmitForReview(now);
            semanticTour.Approve(1, now, now);

            var lexicalTour = Tour.CreateDraft(opUser.Id, null, "Trekking núi rừng Sa Pa", "Leo núi", 900_000m, 2, [saPa.Id], "Sa Pa", policy,
                [TourItineraryItem.Create(1, 1, 10, new TimeOnly(8, 30), 120, null)],
                [TourSchedule.Create(now.AddDays(5), now.AddDays(7), "Gate", 10, now)], now);
            lexicalTour.SubmitForReview(now);
            lexicalTour.Approve(1, now, now);

            db.Tours.AddRange(semanticTour, lexicalTour);
            await db.SaveChangesAsync(CancellationToken.None);
            semanticTourId = semanticTour.Id;
            lexicalTourId = lexicalTour.Id;
        }

        using var client = factory.CreateClient();

        // 1. Semantic intent hit via public GET /api/v1/tours (preserves exact DTO contract).
        provider.NextResult = TourSemanticRetrievalResult.Available([new TourSemanticMatch(semanticTourId, 0.91)]);
        using var hybridResponse = await client.GetAsync("/api/v1/tours?keyword=c%C3%A1p%20treo%20ngh%E1%BB%89%20d%C6%B0%E1%BB%A1ng");
        hybridResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var hybridBody = JsonDocument.Parse(await hybridResponse.Content.ReadAsStringAsync());
        hybridBody.RootElement.GetProperty("totalCount").GetInt64().Should().Be(1);
        hybridBody.RootElement.GetProperty("items").EnumerateArray().Single()
            .GetProperty("tourId").GetString().Should().Be(semanticTourId.ToString());

        // 2. Semantic dependency outage falls back gracefully to SQL lexical (HTTP 200, never 503).
        provider.NextResult = TourSemanticRetrievalResult.Unavailable("SemanticSearch.Timeout");
        using var fallbackResponse = await client.GetAsync("/api/v1/tours?keyword=Sa%20Pa");
        fallbackResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var fallbackBody = JsonDocument.Parse(await fallbackResponse.Content.ReadAsStringAsync());
        fallbackBody.RootElement.GetProperty("totalCount").GetInt64().Should().Be(1);
        fallbackBody.RootElement.GetProperty("items").EnumerateArray().Single()
            .GetProperty("tourId").GetString().Should().Be(lexicalTourId.ToString());
    }

    private static Destination CreateDestination(long id, string name)
    {
        var destination = (Destination)Activator.CreateInstance(typeof(Destination), nonPublic: true)!;
        destination.Id = id;
        typeof(Destination).GetProperty(nameof(Destination.Name))!.SetValue(destination, name);
        return destination;
    }

    private sealed class ToggleableSemanticProvider : ITourSemanticSearchProvider
    {
        public bool IsEnabled => true;
        public TourHybridScoringConfig Scoring => TourHybridScoringConfig.Default;
        public TourSemanticRetrievalResult NextResult { get; set; } = TourSemanticRetrievalResult.Available([]);

        public Task<TourSemanticRetrievalResult> RetrieveCandidatesAsync(string normalizedKeyword, CancellationToken cancellationToken) =>
            Task.FromResult(NextResult);
    }

    private sealed class ThrowingAvailabilityQueryInterceptor : DbCommandInterceptor
    {
        private int _failureCount;

        public int FailureCount => Volatile.Read(ref _failureCount);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(
                    "COUNT_BIG",
                    StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _failureCount);
                throw new InvalidOperationException("Simulated global availability failure.");
            }

            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }
    }
}