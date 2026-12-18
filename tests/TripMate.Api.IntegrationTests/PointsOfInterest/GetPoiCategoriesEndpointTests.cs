using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Domain.Entities;

namespace TripMate.Api.IntegrationTests.PointsOfInterest;

[Collection(nameof(TripMateApiFactory))]
public class GetPoiCategoriesEndpointTests
{
    [Fact]
    public async Task Categories_IncludeRareCategoryOutsideTopHundred_AndCountOnlyVisiblePois()
    {
        await using var factory = new TripMateApiFactory();
        var rareId = await factory.WithDbContextAsync(async db =>
        {
            var common = PoiCategory.Create("Common", null);
            var rare = PoiCategory.Create("Rare", null);
            db.PoiCategories.AddRange(common, rare);
            await db.SaveChangesAsync();
            var now = DateTimeOffset.UtcNow;
            for (int i = 0; i < 100; i++)
                db.PointsOfInterest.Add(PointOfInterest.Create(common, $"Alpha {i}", 16m, 108m, 1, now));
            db.PointsOfInterest.Add(PointOfInterest.Create(rare, "Zulu", 16m, 108m, 1, now));
            var hidden = PointOfInterest.Create(rare, "Hidden", 16m, 108m, 1, now);
            hidden.TryDeactivate(now.AddMinutes(1));
            db.PointsOfInterest.Add(hidden);
            await db.SaveChangesAsync();
            return rare.Id;
        });

        using var client = factory.CreateClient();
        var page = await client.GetFromJsonAsync<PagedPoiResponseDto>("/api/v1/pois?sort=rating&pageSize=100");
        page!.Items.Should().HaveCount(100).And.NotContain(p => p.CategoryId == rareId);
        var rows = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/pois/categories");
        rows!.Sum(r => r.GetProperty("poiCount").GetInt32()).Should().Be(page.TotalCount);
        var row = rows!.Single(r => r.GetProperty("id").GetInt32() == rareId);
        row.GetProperty("name").GetString().Should().Be("Rare");
        row.GetProperty("poiCount").GetInt32().Should().Be(1);
    }
}