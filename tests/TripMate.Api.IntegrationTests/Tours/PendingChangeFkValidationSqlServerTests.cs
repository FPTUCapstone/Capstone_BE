using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Tours;

/// <summary>
/// QA-P1-TM82-be-validations (spec §1, plan Task 1): Save and Submit on a pending-change must
/// reject a nonexistent/deactivated category or point of interest up front (400), rather than
/// letting it survive into Approve where it previously only surfaced as an opaque 503 (post
/// PR #264) or a 500 crash (pre PR #264).
/// </summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class PendingChangeFkValidationSqlServerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Save_WithNonexistentCategoryId_FailsWithCategoryNotFound()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedApprovedTourAsync(database);
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorUserId, UserRole.TourOperator);

        var pendingChangeId = await CreatePendingChangeAsync(operatorClient, seed.TourId);
        var saveResponse = await operatorClient.PutAsJsonAsync(
            $"/api/v1/operator/tours/{seed.TourId}/pending-changes/{pendingChangeId}",
            BuildSaveBody(categoryId: 999_999, poiId: seed.PoiId, destinationId: seed.DestinationId));

        var saveBody = await saveResponse.Content.ReadAsStringAsync();
        saveResponse.StatusCode.Should().Be(HttpStatusCode.NotFound, saveBody);
        saveBody.Should().Contain("operator_tour.category_not_found");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Save_WithInactivePoi_FailsWithPoiNotFound()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedApprovedTourAsync(database);
        await using (var deactivateContext = database.CreateDbContext())
        {
            var poi = await deactivateContext.PointsOfInterest.SingleAsync(p => p.Id == seed.PoiId);
            poi.TryDeactivate(Now);
            await deactivateContext.SaveChangesAsync();
        }
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorUserId, UserRole.TourOperator);

        var pendingChangeId = await CreatePendingChangeAsync(operatorClient, seed.TourId);
        var saveResponse = await operatorClient.PutAsJsonAsync(
            $"/api/v1/operator/tours/{seed.TourId}/pending-changes/{pendingChangeId}",
            BuildSaveBody(categoryId: null, poiId: seed.PoiId, destinationId: seed.DestinationId));

        saveResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await saveResponse.Content.ReadAsStringAsync()).Should().Contain("operator_tour.poi_not_found");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Save_WithNonexistentCancellationPolicyTemplateId_FailsWithCancellationPolicyUnavailable()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedApprovedTourAsync(database);
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorUserId, UserRole.TourOperator);

        var pendingChangeId = await CreatePendingChangeAsync(operatorClient, seed.TourId);
        var saveResponse = await operatorClient.PutAsJsonAsync(
            $"/api/v1/operator/tours/{seed.TourId}/pending-changes/{pendingChangeId}",
            BuildSaveBody(categoryId: null, poiId: seed.PoiId, destinationId: seed.DestinationId,
                cancellationPolicyTemplateId: 999_999));

        var saveBody = await saveResponse.Content.ReadAsStringAsync();
        saveResponse.StatusCode.Should().Be(HttpStatusCode.NotFound, saveBody);
        saveBody.Should().Contain("operator_tour.cancellation_policy_unavailable");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Save_WithInactiveCancellationPolicyTemplateId_FailsWithCancellationPolicyUnavailable()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedApprovedTourAsync(database);
        await using (var deactivateContext = database.CreateDbContext())
        {
            var policy = await deactivateContext.CancellationPolicyTemplates.SingleAsync(p => p.Id == seed.PolicyTemplateId);
            typeof(CancellationPolicyTemplate).GetProperty(nameof(CancellationPolicyTemplate.IsActive))!
                .SetValue(policy, false);
            await deactivateContext.SaveChangesAsync();
        }
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorUserId, UserRole.TourOperator);

        var pendingChangeId = await CreatePendingChangeAsync(operatorClient, seed.TourId);
        var saveResponse = await operatorClient.PutAsJsonAsync(
            $"/api/v1/operator/tours/{seed.TourId}/pending-changes/{pendingChangeId}",
            BuildSaveBody(categoryId: null, poiId: seed.PoiId, destinationId: seed.DestinationId));

        var saveBody = await saveResponse.Content.ReadAsStringAsync();
        saveResponse.StatusCode.Should().Be(HttpStatusCode.NotFound, saveBody);
        saveBody.Should().Contain("operator_tour.cancellation_policy_unavailable");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Submit_WhenPoiWasDeactivatedAfterSave_FailsWithPoiNotFound()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedApprovedTourAsync(database);
        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorUserId, UserRole.TourOperator);

        var pendingChangeId = await CreatePendingChangeAsync(operatorClient, seed.TourId);
        var saveResponse = await operatorClient.PutAsJsonAsync(
            $"/api/v1/operator/tours/{seed.TourId}/pending-changes/{pendingChangeId}",
            BuildSaveBody(categoryId: null, poiId: seed.PoiId, destinationId: seed.DestinationId));
        saveResponse.IsSuccessStatusCode.Should().BeTrue(await saveResponse.Content.ReadAsStringAsync());

        await using (var deactivateContext = database.CreateDbContext())
        {
            var poi = await deactivateContext.PointsOfInterest.SingleAsync(p => p.Id == seed.PoiId);
            poi.TryDeactivate(Now);
            await deactivateContext.SaveChangesAsync();
        }

        var submitResponse = await operatorClient.PostAsync(
            $"/api/v1/operator/tours/{seed.TourId}/pending-changes/{pendingChangeId}/submit", content: null);

        submitResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await submitResponse.Content.ReadAsStringAsync()).Should().Contain("operator_tour.poi_not_found");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task SaveAndSubmit_WithActiveTourCategory_SucceedsAgainstSqlServerFk()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await SeedApprovedTourAsync(database);
        int tourCategoryId;
        await using (var catContext = database.CreateDbContext())
        {
            var tourCategory = TourCategory.Create($"CAT_{Guid.NewGuid():N}"[..16], "Cultural Tours");
            catContext.TourCategories.Add(tourCategory);
            await catContext.SaveChangesAsync();
            tourCategoryId = tourCategory.Id;
        }

        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var operatorClient = factory.CreateAuthenticatedClient(seed.OperatorUserId, UserRole.TourOperator);

        var pendingChangeId = await CreatePendingChangeAsync(operatorClient, seed.TourId);
        var saveResponse = await operatorClient.PutAsJsonAsync(
            $"/api/v1/operator/tours/{seed.TourId}/pending-changes/{pendingChangeId}",
            BuildSaveBody(categoryId: tourCategoryId, poiId: seed.PoiId, destinationId: seed.DestinationId));
        saveResponse.IsSuccessStatusCode.Should().BeTrue(await saveResponse.Content.ReadAsStringAsync());

        var submitResponse = await operatorClient.PostAsync(
            $"/api/v1/operator/tours/{seed.TourId}/pending-changes/{pendingChangeId}/submit", content: null);
        submitResponse.IsSuccessStatusCode.Should().BeTrue(await submitResponse.Content.ReadAsStringAsync());
    }

    private object BuildSaveBody(int? categoryId, long poiId, long destinationId, long? cancellationPolicyTemplateId = null) => new
    {
        categoryId,
        title = "Updated title",
        description = "Updated description",
        basePrice = 1_500_000m,
        durationDays = 1,
        destinationIds = new[] { destinationId },
        cancellationPolicyTemplateId = cancellationPolicyTemplateId ?? _policyTemplateId,
        itineraryItems = new[]
        {
            new { dayNo = 1, sequenceNo = 1, poiId, stayDurationMinutes = 60 },
        },
        schedules = new[]
        {
            new
            {
                startAtUtc = Now.AddDays(10),
                endAtUtc = Now.AddDays(10).AddHours(8),
                totalCapacity = 10,
            },
        },
    };

    private long _policyTemplateId;

    private static async Task<long> CreatePendingChangeAsync(HttpClient operatorClient, long tourId)
    {
        var createResponse = await operatorClient.PostAsync($"/api/v1/operator/tours/{tourId}/pending-changes", content: null);
        var body = await createResponse.Content.ReadAsStringAsync();
        createResponse.IsSuccessStatusCode.Should().BeTrue(
            $"create pending-change for tour {tourId} returned {createResponse.StatusCode}: {body}");
        var created = System.Text.Json.JsonDocument.Parse(body).RootElement;
        return created.GetProperty("id").GetInt64();
    }

    private sealed record SeedResult(long OperatorUserId, long TourId, long PoiId, long DestinationId, long PolicyTemplateId);

    private async Task<SeedResult> SeedApprovedTourAsync(SqlServerTestDatabase database)
    {
        await using var context = database.CreateDbContext();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var operatorUser = new User
        {
            Role = UserRole.TourOperator,
            Email = $"op-{suffix}@tripmate.test",
            FullName = "Operator",
            Status = AccountStatus.Active,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        };
        context.Users.Add(operatorUser);
        await context.SaveChangesAsync();

        context.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = operatorUser.Id,
            CompanyName = "SQL Tours",
            TaxCode = $"TX-{suffix}",
            BusinessLicenseNo = $"BL-{suffix}",
            ApprovalStatus = OperatorApprovalStatus.Approved,
            CreatedAtUtc = Now,
            UpdatedAtUtc = Now,
        });

        var category = PoiCategory.Create("Heritage Site", null);
        context.PoiCategories.Add(category);
        var poi = PointOfInterest.Create(category, "Ancient Town", 15.88m, 108.33m, operatorUser.Id, Now);
        context.PointsOfInterest.Add(poi);

        var destination = (Destination)Activator.CreateInstance(typeof(Destination), nonPublic: true)!;
        typeof(Destination).GetProperty(nameof(Destination.Name))!.SetValue(destination, "Hoi An");
        context.Destinations.Add(destination);

        var policy = CancellationPolicyTemplate.Create("Standard Policy", null, Now,
            [CancellationPolicyTemplateRule.Create(30, 0), CancellationPolicyTemplateRule.Create(0, 100)]);
        context.CancellationPolicyTemplates.Add(policy);
        await context.SaveChangesAsync();
        _policyTemplateId = policy.Id;

        var tour = Tour.CreateDraft(
            operatorUser.Id, categoryId: null, $"SQL FK Validation Tour {suffix}",
            "Tour used to test pending-change FK validation.", 1_500_000m, durationDays: 1,
            destinationIds: [destination.Id], destinationSummary: "Hoi An", policy,
            [TourItineraryItem.Create(1, 1, poi.Id, new TimeOnly(8, 0), 120, null)],
            [TourSchedule.Create(Now.Date.AddDays(10).AddHours(8), Now.Date.AddDays(10).AddHours(20),
                "Hoi An Gate", 10, Now, adultPrice: 1_500_000m)],
            Now);
        context.Tours.Add(tour);
        tour.SubmitForReview(Now);
        tour.Approve(operatorUser.Id, Now);
        await context.SaveChangesAsync();

        return new SeedResult(operatorUser.Id, tour.Id, poi.Id, destination.Id, policy.Id);
    }
}