using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public class PoiGuideEndpointTests
{
    [Fact]
    public async Task Guide_PreservesPublicMaster_AndRequiresActiveAdministratorForPublication()
    {
        await using var factory = new TripMateApiFactory();
        var now = DateTimeOffset.UtcNow.AddMinutes(-1);
        var seed = await factory.WithDbContextAsync(async db =>
        {
            User Actor(UserRole role) => new()
            {
                Email = $"{Guid.NewGuid():N}@example.com",
                FullName = "Editor",
                Role = role,
                Status = AccountStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            var admin = Actor(UserRole.Administrator);
            var staff = Actor(UserRole.Staff);
            var category = PoiCategory.Create("Rare", null);
            db.Users.AddRange(staff, admin);
            db.PoiCategories.Add(category);
            await db.SaveChangesAsync();
            var poi = PointOfInterest.Create(category, "Coast", 16m, 108m, staff.Id, now);
            poi.AddOpeningHour(PoiOpeningHour.Create(1, new TimeOnly(8, 0), new TimeOnly(16, 0), false));
            poi.ConfigurePlanningMetadata(50000, "https://example.org/venue", now.AddDays(-8));
            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();
            return (poi.Id, Staff: staff.Id, Admin: admin.Id);
        });
        using var guest = factory.CreateClient();
        async Task CheckPlanning()
        {
            await factory.WithDbContextAsync(async db =>
            {
                var poi = await db.PointsOfInterest.AsNoTracking().Include(p => p.OpeningHours)
                    .Include(p => p.Category).SingleAsync(p => p.Id == seed.Id);
                var stays = await PlanningPoiEligibility.AccommodationPoiIdsAsync(db, default);
                PlanningPoiEligibility.IsPlanningReady(poi).Should().BeTrue();
                PlanningPoiEligibility.IsAutoSchedulable(poi, stays).Should().BeTrue();
                PlanningPoiEligibility.ChosenPlaceBlockReason(poi, stays, poi.Id).Should().BeNull();
                poi.EstimatedVisitCost.Should().Be(50000);
                poi.SourceUrl.Should().Be("https://example.org/venue");
                poi.VerifiedAtUtc.Should().Be(now.AddDays(-8));
                poi.OpeningHours.Single().OpenTime.Should().Be(new TimeOnly(8, 0));
                return poi.Id;
            });
        }
        await CheckPlanning();
        using var staff = factory.CreateAuthenticatedClient(seed.Staff, UserRole.Staff);
        using var admin = factory.CreateAuthenticatedClient(seed.Admin, UserRole.Administrator);
        string url = $"/api/v1/admin/pois/{seed.Id}/guide";
        string detail = $"/api/v1/pois/{seed.Id}";
        (await guest.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await staff.GetAsync("/api/v1/admin/pois/999999/guide")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var input = new
        {
            expectedUpdatedAtUtc = now,
            payload = new { schemaVersion = 1, highlights = new[] { "A coastal path" } },
            evidence = new[] { new { fieldPath = "highlights[0]", url = "https://example.org/path",
                publisher = "Office", checkedAtUtc = now, validUntil = now.AddDays(15) } }
        };
        (await staff.PutAsJsonAsync(url, new { expectedUpdatedAtUtc = now })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var saved = await staff.PutAsJsonAsync(url, input);
        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        var state = await saved.Content.ReadFromJsonAsync<JsonElement>();
        var id = state.GetProperty("draft").GetProperty("revisionId").GetInt64();
        var token = state.GetProperty("expectedVersion").GetString();
        (await guest.GetStringAsync(detail)).Should().NotContain("A coastal path");
        (await staff.PutAsJsonAsync(url, input)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var publish = new { expectedUpdatedAtUtc = now, expectedVersion = token };
        (await staff.PostAsJsonAsync($"{url}/{id}/publish", publish)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var response = await admin.PostAsJsonAsync($"{url}/{id}/publish", publish);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var read = await guest.GetFromJsonAsync<JsonElement>(detail);
        read.GetProperty("guide").GetProperty("highlights")[0].GetString().Should().Be("A coastal path");
        read.GetProperty("updatedAtUtc").GetDateTimeOffset().Should().Be(now);
        await CheckPlanning();
        read.ToString().Should().NotContain("editorId").And.NotContain("reviewerId");
        var published = await response.Content.ReadFromJsonAsync<JsonElement>();
        var restore = new { expectedUpdatedAtUtc = now, expectedVersion = published.GetProperty("expectedVersion").GetString() };
        var restored = await admin.PostAsJsonAsync($"{url}/{id}/restore", restore);
        restored.StatusCode.Should().Be(HttpStatusCode.OK);
        await CheckPlanning();
        (await admin.PostAsJsonAsync($"{url}/{id}/restore", restore)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}