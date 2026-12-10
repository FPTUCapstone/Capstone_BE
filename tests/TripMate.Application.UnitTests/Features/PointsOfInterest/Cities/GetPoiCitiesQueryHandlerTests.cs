using FluentAssertions;

using TripMate.Application.Features.PointsOfInterest.Cities;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.PointsOfInterest.Cities;

public class GetPoiCitiesQueryHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Handle_ReturnsActiveCitiesWithCountAndCenterOrderedByCount()
    {
        await using var dbContext = TestDbContext.Create();
        var category = PoiCategory.Create("Attraction", null);
        dbContext.PoiCategories.Add(category);
        await dbContext.SaveChangesAsync();

        await Seed(dbContext, category, "A", "Đà Nẵng", 16.0m, 108.0m, PointOfInterestStatus.Active);
        await Seed(dbContext, category, "B", "Đà Nẵng", 16.2m, 108.2m, PointOfInterestStatus.Active);
        await Seed(dbContext, category, "C", "Đà Nẵng", 45m, 100m, PointOfInterestStatus.Inactive);
        await Seed(dbContext, category, "D", "Huế", 16.46m, 107.59m, PointOfInterestStatus.Active);
        await Seed(dbContext, category, "E", null, 10m, 10m, PointOfInterestStatus.Active);

        var handler = new GetPoiCitiesQueryHandler(dbContext);
        var result = await handler.Handle(new GetPoiCitiesQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(2);
        result.Value[0].City.Should().Be("Đà Nẵng");
        result.Value[0].PoiCount.Should().Be(2);
        result.Value[0].CenterLatitude.Should().BeApproximately(16.1m, 0.0001m);
        result.Value[0].CenterLongitude.Should().BeApproximately(108.1m, 0.0001m);
        result.Value[1].City.Should().Be("Huế");
        result.Value[1].PoiCount.Should().Be(1);
    }

    private static async Task Seed(
        TestDbContext dbContext,
        PoiCategory category,
        string name,
        string? city,
        decimal latitude,
        decimal longitude,
        PointOfInterestStatus status)
    {
        var poi = PointOfInterest.Create(category, name, latitude, longitude, 1, Now);
        poi.SetCity(city);
        dbContext.PointsOfInterest.Add(poi);
        await dbContext.SaveChangesAsync();
        if (status != PointOfInterestStatus.Active)
        {
            dbContext.Entry(poi).Property(p => p.Status).CurrentValue = status;
            await dbContext.SaveChangesAsync();
        }
    }
}
