using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.Tours;

[Collection(nameof(TripMateApiFactory))]
public sealed class TourMarketPricesEndpointTests
{
    [Fact]
    public async Task PublicGetMarketPrices_ReturnsSortedActiveReferencesSummaryAndQuickLinks()
    {
        await using var factory = new TripMateApiFactory();
        long tourId = await SeedTourWithReferencesAsync(factory, 701, publish: true, withReferences: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/v1/tours/{tourId}/market-prices");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement root = body.RootElement;

        root.GetProperty("tourId").GetString().Should().Be(tourId.ToString());
        root.GetProperty("tripMatePrice").GetInt64().Should().Be(1_350_000);
        root.GetProperty("summary").GetProperty("referenceCount").GetInt32().Should().Be(2);
        root.GetProperty("summary").GetProperty("lowestExternalPrice").GetInt64().Should().Be(1_400_000);
        root.GetProperty("summary").GetProperty("averageExternalPrice").GetInt64().Should().Be(1_500_000);
        root.GetProperty("summary").GetProperty("position").GetString().Should().Be("Cheaper");

        JsonElement refs = root.GetProperty("references");
        refs.GetArrayLength().Should().Be(2);
        refs[0].GetProperty("sourceName").GetString().Should().Be("Traveloka");
        refs[0].GetProperty("priceVnd").GetInt64().Should().Be(1_400_000);
        refs[1].GetProperty("sourceName").GetString().Should().Be("Klook");
        refs[1].GetProperty("priceVnd").GetInt64().Should().Be(1_600_000);

        root.GetProperty("quickSearchLinks").GetArrayLength().Should().Be(4);
    }

    [Fact]
    public async Task PublicGetMarketPrices_WhenNoReferences_ReturnsNoReferencesAndQuickLinks()
    {
        await using var factory = new TripMateApiFactory();
        long tourId = await SeedTourWithReferencesAsync(factory, 702, publish: true, withReferences: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/v1/tours/{tourId}/market-prices");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("summary").GetProperty("referenceCount").GetInt32().Should().Be(0);
        body.RootElement.GetProperty("summary").GetProperty("position").GetString().Should().Be("NoReferences");
        body.RootElement.GetProperty("references").GetArrayLength().Should().Be(0);
        body.RootElement.GetProperty("quickSearchLinks").GetArrayLength().Should().Be(4);
    }

    [Fact]
    public async Task PublicGetMarketPrices_ForDraftOrMissingTour_ReturnsNotFound()
    {
        await using var factory = new TripMateApiFactory();
        long draftId = await SeedTourWithReferencesAsync(factory, 703, publish: false, withReferences: true);
        using var client = factory.CreateClient();

        using var draftResp = await client.GetAsync($"/api/v1/tours/{draftId}/market-prices");
        using var missingResp = await client.GetAsync("/api/v1/tours/9999999/market-prices");

        draftResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        missingResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PublicBatchSummaries_ReturnsOnlyPublishedToursWithActiveReferences()
    {
        await using var factory = new TripMateApiFactory();
        long withRefs = await SeedTourWithReferencesAsync(factory, 704, publish: true, withReferences: true);
        long withoutRefs = await SeedTourWithReferencesAsync(factory, 705, publish: true, withReferences: false);
        long draftWithRefs = await SeedTourWithReferencesAsync(factory, 706, publish: false, withReferences: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            $"/api/v1/tours/market-price-summaries?tourIds={withRefs},{withoutRefs},{draftWithRefs}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement items = body.RootElement.GetProperty("items");
        items.GetArrayLength().Should().Be(1);
        items[0].GetProperty("tourId").GetString().Should().Be(withRefs.ToString());
        items[0].GetProperty("summary").GetProperty("referenceCount").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task PublicBatchSummaries_RejectsInvalidTourIds()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/tours/market-price-summaries?tourIds=abc");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AdminCrud_AllowsStaffAndAdministrator_BlocksTravelerAndRecordsAuditLogs()
    {
        await using var factory = new TripMateApiFactory();
        long tourId = await SeedTourWithReferencesAsync(factory, 707, publish: true, withReferences: false);
        await SeedStaffAndAdminUsersAsync(factory, staffId: 801, adminId: 802);

        using var travelerClient = factory.CreateAuthenticatedClient(901, UserRole.Traveler);
        using var forbiddenResp = await travelerClient.GetAsync($"/api/v1/admin/tours/{tourId}/market-prices");
        forbiddenResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var staffClient = factory.CreateAuthenticatedClient(801, UserRole.Staff);
        using var createResp = await staffClient.PostAsJsonAsync(
            $"/api/v1/admin/tours/{tourId}/market-prices",
            new
            {
                sourceName = "Klook",
                externalTourTitle = "Tour Bà Nà Klook 1 ngày",
                externalUrl = "https://www.klook.com/vi/search/result/?query=Ba+Na",
                priceVnd = 1_450_000L,
                durationDays = 1,
                inclusionsSummary = "Cáp treo, buffet trưa, xe đưa đón",
                notes = "Gói ghép đoàn",
                observedAtUtc = DateTimeOffset.UtcNow.AddHours(-2),
                isActive = true,
            });

        createResp.StatusCode.Should().Be(HttpStatusCode.Created);
        using var createdJson = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        string refId = createdJson.RootElement.GetProperty("referenceId").GetString()!;
        createdJson.RootElement.GetProperty("priceDiffVnd").GetInt64().Should().Be(100_000);

        using var adminClient = factory.CreateAuthenticatedClient(802, UserRole.Administrator);
        using var listResp = await adminClient.GetAsync("/api/v1/admin/tours/market-prices?keyword=Bà");
        listResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var listJson = JsonDocument.Parse(await listResp.Content.ReadAsStringAsync());
        listJson.RootElement.GetProperty("totalCount").GetInt32().Should().BeGreaterThanOrEqualTo(1);

        using var updateResp = await adminClient.PutAsJsonAsync(
            $"/api/v1/admin/tours/{tourId}/market-prices/{refId}",
            new
            {
                sourceName = "Klook",
                externalTourTitle = "Tour Bà Nà Klook 1 ngày (Cập nhật)",
                externalUrl = "https://www.klook.com/vi/search/result/?query=Ba+Na+Updated",
                priceVnd = 1_490_000L,
                durationDays = 1,
                inclusionsSummary = "Cáp treo, buffet trưa, xe đưa đón",
                notes = "Đã cập nhật cuối tuần",
                observedAtUtc = DateTimeOffset.UtcNow.AddHours(-1),
                isActive = false,
            });

        updateResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var updatedJson = JsonDocument.Parse(await updateResp.Content.ReadAsStringAsync());
        updatedJson.RootElement.GetProperty("priceVnd").GetInt64().Should().Be(1_490_000);
        updatedJson.RootElement.GetProperty("isActive").GetBoolean().Should().BeFalse();

        // Inactive reference must not appear in public response
        using var publicClient = factory.CreateClient();
        using var publicResp = await publicClient.GetAsync($"/api/v1/tours/{tourId}/market-prices");
        using var publicJson = JsonDocument.Parse(await publicResp.Content.ReadAsStringAsync());
        publicJson.RootElement.GetProperty("references").GetArrayLength().Should().Be(0);

        using var deleteResp = await staffClient.DeleteAsync($"/api/v1/admin/tours/{tourId}/market-prices/{refId}");
        deleteResp.StatusCode.Should().Be(HttpStatusCode.NoContent);

        int auditCount = await factory.WithDbContextAsync(db => db.AuditLogs
            .CountAsync(log => log.AffectedEntity == TourMarketPriceReference.AuditEntityName));
        auditCount.Should().Be(3);
    }

    [Fact]
    public async Task AdminCreate_RejectsInvalidUrlWithBadRequest()
    {
        await using var factory = new TripMateApiFactory();
        long tourId = await SeedTourWithReferencesAsync(factory, 708, publish: true, withReferences: false);
        await SeedStaffAndAdminUsersAsync(factory, staffId: 803, adminId: 804);

        using var staffClient = factory.CreateAuthenticatedClient(803, UserRole.Staff);
        using var response = await staffClient.PostAsJsonAsync(
            $"/api/v1/admin/tours/{tourId}/market-prices",
            new
            {
                sourceName = "Klook",
                externalTourTitle = "Tour test",
                externalUrl = "javascript:alert(1)",
                priceVnd = 1_000_000L,
                durationDays = 1,
            });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static Task SeedStaffAndAdminUsersAsync(TripMateApiFactory factory, long staffId, long adminId) =>
        factory.WithDbContextAsync<int>(async db =>
        {
            db.Users.AddRange(
                new User
                {
                    Id = staffId,
                    Email = $"staff-{staffId}@test.local",
                    FullName = "Staff User",
                    Role = UserRole.Staff,
                    Status = AccountStatus.Active,
                },
                new User
                {
                    Id = adminId,
                    Email = $"admin-{adminId}@test.local",
                    FullName = "Admin User",
                    Role = UserRole.Administrator,
                    Status = AccountStatus.Active,
                });
            await db.SaveChangesAsync();
            return 0;
        });

    private static Task<long> SeedTourWithReferencesAsync(
        TripMateApiFactory factory,
        long operatorId,
        bool publish,
        bool withReferences) =>
        factory.WithDbContextAsync(async db =>
        {
            var user = new User
            {
                Id = operatorId,
                Email = $"mp-operator-{operatorId}@test.local",
                FullName = "Market Price Operator",
                Role = UserRole.TourOperator,
                Status = AccountStatus.Active,
            };
            db.Users.Add(user);
            db.OperatorProfiles.Add(new OperatorProfile
            {
                UserId = operatorId,
                User = user,
                CompanyName = "Danang Sun Tours",
                TaxCode = $"TAX-MP-{operatorId}",
                BusinessLicenseNo = $"LIC-MP-{operatorId}",
                ContactPhone = "0905000111",
                ContactAddress = "Da Nang",
                ApprovalStatus = OperatorApprovalStatus.Approved,
            });
            var category = PoiCategory.Create($"Category {operatorId}", null);
            db.PoiCategories.Add(category);
            var poi = PointOfInterest.Create(category, $"POI {operatorId}", 16.05m, 108.20m, operatorId, DateTimeOffset.UtcNow);
            db.PointsOfInterest.Add(poi);
            var destination = (Destination)Activator.CreateInstance(typeof(Destination), nonPublic: true)!;
            typeof(Destination).GetProperty(nameof(Destination.Name))!.SetValue(destination, "Đà Nẵng");
            db.Destinations.Add(destination);
            var policy = CancellationPolicyTemplate.Create(
                $"Policy {operatorId}",
                null,
                DateTimeOffset.UtcNow,
                [CancellationPolicyTemplateRule.Create(14, 0), CancellationPolicyTemplateRule.Create(0, 100)]);
            db.CancellationPolicyTemplates.Add(policy);
            await db.SaveChangesAsync();

            DateTimeOffset now = DateTimeOffset.UtcNow;
            var tour = Tour.CreateDraft(
                operatorId,
                categoryId: null,
                "Bà Nà Hills & Cầu Vàng trọn gói",
                "Tour trải nghiệm Bà Nà Hills trong ngày.",
                1_350_000m,
                durationDays: 1,
                destinationIds: [destination.Id],
                destinationSummary: "Đà Nẵng",
                policy,
                [TourItineraryItem.Create(1, 1, poi.Id, null, 120, null)],
                [TourSchedule.Create(now.AddDays(20), now.AddDays(21), "Đà Nẵng", 20, now, adultPrice: 1_350_000m)],
                now,
                "Cáp treo, buffet trưa, xe đưa đón",
                null);
            if (publish)
            {
                tour.SubmitForReview(now);
                tour.Approve(2, now);
                tour.Publish(2, now);
            }

            db.Tours.Add(tour);
            if (withReferences)
            {
                db.TourMarketPriceReferences.AddRange(
                    TourMarketPriceReference.Create(
                        tour,
                        "Klook",
                        "Tour Bà Nà Hills Klook 1 ngày",
                        "https://www.klook.com/vi/search/result/?query=Ba+Na",
                        1_600_000m,
                        1,
                        now.AddDays(-1),
                        actorUserId: null,
                        nowUtc: now,
                        inclusionsSummary: "Xe đưa đón, cáp treo, buffet trưa",
                        notes: "Gói ghép đoàn"),
                    TourMarketPriceReference.Create(
                        tour,
                        "Traveloka",
                        "Tour Bà Nà Hills Traveloka 1 ngày",
                        "https://www.traveloka.com/vi-vn/activities/search?st=Ba+Na",
                        1_400_000m,
                        1,
                        now.AddHours(-6),
                        actorUserId: null,
                        nowUtc: now,
                        inclusionsSummary: "Xe đưa đón, cáp treo, buffet trưa"),
                    TourMarketPriceReference.Create(
                        tour,
                        "HiddenSeller",
                        "Inactive ref",
                        "https://example.com/hidden",
                        900_000m,
                        1,
                        now.AddDays(-2),
                        actorUserId: null,
                        nowUtc: now,
                        isActive: false));
            }

            await db.SaveChangesAsync();
            return tour.Id;
        });
}