using FluentAssertions;

using TripMate.Application.Features.CommercialServices.Nearby;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Nearby;

/// <summary>TM-231 spec §12.1 N3–N7.</summary>
public sealed class GetNearbyCommercialServicesQueryHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 3, 0, 0, TimeSpan.Zero);
    private const decimal OriginLatitude = 16.054m;
    private const decimal OriginLongitude = 108.202m;

    [Fact]
    public async Task Handle_ReturnsServicesInsideRadiusNearestFirst_WithDistance()
    {
        await using var db = TestDbContext.Create();
        var far = await SeedAsync(db, "Far Hotel", OriginLatitude + 0.03m, OriginLongitude);      // ~3.3 km
        var near = await SeedAsync(db, "Near Hotel", OriginLatitude + 0.005m, OriginLongitude);   // ~0.55 km
        await SeedAsync(db, "Outside Hotel", OriginLatitude + 0.06m, OriginLongitude);           // ~6.6 km

        var result = await Handle(db, new GetNearbyCommercialServicesQuery(OriginLatitude, OriginLongitude, null, null));

        result.IsSuccess.Should().BeTrue();
        result.Value.RadiusKm.Should().Be(GetNearbyCommercialServicesQuery.DefaultRadiusKm);
        result.Value.TotalCount.Should().Be(2);
        result.Value.Items.Select(item => item.Id).Should().Equal(near.Id, far.Id);
        result.Value.Items[0].DistanceKm.Should().BeApproximately(0.55m, 0.01m);
        result.Value.Items[1].DistanceKm.Should().BeApproximately(3.32m, 0.01m);
    }

    [Fact]
    public async Task Handle_ExcludesPointInsideBoundingBoxCornerButOutsideCircle()
    {
        await using var db = TestDbContext.Create();
        // 4 km north and 4 km east → ~5.66 km away, inside the 5 km square, outside the circle.
        var kmPerLongitudeDegree = 111.320m * (decimal)Math.Cos((double)OriginLatitude * Math.PI / 180d);
        await SeedAsync(db, "Corner", OriginLatitude + 4m / 110.574m,
            OriginLongitude + decimal.Round(4m / kmPerLongitudeDegree, 6));

        var result = await Handle(db, new GetNearbyCommercialServicesQuery(OriginLatitude, OriginLongitude, 5m, null));

        result.Value.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_UsesCoordinatesRoundedToThreeDecimals()
    {
        await using var db = TestDbContext.Create();
        // Raw origin 16.0004 → 0.0995 km away (inside 0.1 km); rounded origin 16.000 → 0.1437 km (outside).
        await SeedAsync(db, "Edge", 16.0013m, 108m);

        var result = await Handle(db, new GetNearbyCommercialServicesQuery(16.0004m, 108m, 0.1m, null));

        result.Value.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task Handle_MatchesAcrossTheAntimeridian()
    {
        await using var db = TestDbContext.Create();
        var east = await SeedAsync(db, "Across", 0m, -179.99m);

        var result = await Handle(db, new GetNearbyCommercialServicesQuery(0m, 179.99m, 5m, null));

        result.Value.Items.Should().ContainSingle(item => item.Id == east.Id)
            .Which.DistanceKm.Should().BeApproximately(2.23m, 0.01m);
    }

    [Fact]
    public async Task Handle_NearThePole_DoesNotFilterByLongitude()
    {
        await using var db = TestDbContext.Create();
        var polar = await SeedAsync(db, "Polar", 89.99m, -170m);

        var result = await Handle(db, new GetNearbyCommercialServicesQuery(90m, 10m, 5m, null));

        result.Value.Items.Select(item => item.Id).Should().Equal(polar.Id);
    }

    [Fact]
    public async Task Handle_TiesAreOrderedById_AndPagingIsStable()
    {
        await using var db = TestDbContext.Create();
        var first = await SeedAsync(db, "Twin A", OriginLatitude + 0.01m, OriginLongitude);
        var second = await SeedAsync(db, "Twin B", OriginLatitude + 0.01m, OriginLongitude);

        var page1 = await Handle(db, new GetNearbyCommercialServicesQuery(OriginLatitude, OriginLongitude, null, null, 1, 1));
        var page2 = await Handle(db, new GetNearbyCommercialServicesQuery(OriginLatitude, OriginLongitude, null, null, 2, 1));
        var page3 = await Handle(db, new GetNearbyCommercialServicesQuery(OriginLatitude, OriginLongitude, null, null, 3, 1));

        page1.Value.Items.Single().Id.Should().Be(Math.Min(first.Id, second.Id));
        page2.Value.Items.Single().Id.Should().Be(Math.Max(first.Id, second.Id));
        page1.Value.TotalPages.Should().Be(2);
        page3.Value.Items.Should().BeEmpty();
        page3.Value.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task Handle_FiltersByCategory()
    {
        await using var db = TestDbContext.Create();
        await SeedAsync(db, "Hotel", OriginLatitude, OriginLongitude);
        var ride = await SeedAsync(db, "Ride", OriginLatitude, OriginLongitude, CommercialService.CategoryVehicle);

        var result = await Handle(db, new GetNearbyCommercialServicesQuery(
            OriginLatitude, OriginLongitude, null, CommercialService.CategoryVehicle));

        result.Value.Items.Select(item => item.Id).Should().Equal(ride.Id);
    }

    [Theory]
    [InlineData(Exclusion.NoPoi)]
    [InlineData(Exclusion.InactivePoi)]
    [InlineData(Exclusion.InactiveProvider)]
    [InlineData(Exclusion.LockedAccount)]
    [InlineData(Exclusion.MustChangePassword)]
    [InlineData(Exclusion.UnavailableService)]
    [InlineData(Exclusion.NoAccount)]
    public async Task Handle_ExcludesIneligibleServices(Exclusion exclusion)
    {
        await using var db = TestDbContext.Create();
        await SeedAsync(db, "Hidden", OriginLatitude, OriginLongitude, exclusion: exclusion);

        var result = await Handle(db, new GetNearbyCommercialServicesQuery(OriginLatitude, OriginLongitude, null, null));

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(0);
        result.Value.TotalPages.Should().Be(0);
        result.Value.Items.Should().BeEmpty();
    }

    public enum Exclusion
    {
        None,
        NoPoi,
        InactivePoi,
        InactiveProvider,
        LockedAccount,
        MustChangePassword,
        UnavailableService,
        NoAccount,
    }

    private static Task<TripMate.Application.Common.Models.Result<NearbyCommercialServicePageDto>> Handle(
        TestDbContext db, GetNearbyCommercialServicesQuery query) =>
        new GetNearbyCommercialServicesQueryHandler(db).Handle(query, CancellationToken.None);

    private static async Task<CommercialService> SeedAsync(
        TestDbContext db,
        string name,
        decimal latitude,
        decimal longitude,
        string category = CommercialService.CategoryHotel,
        Exclusion exclusion = Exclusion.None)
    {
        var provider = ServiceProvider.Create(name + " Co", category,
            exclusion == Exclusion.InactiveProvider ? ServiceProvider.StatusInactive : ServiceProvider.StatusActive);
        if (exclusion != Exclusion.NoAccount)
        {
            var user = new User
            {
                FullName = name + " Owner",
                Email = $"{Guid.NewGuid():N}@example.test",
                Role = UserRole.ServiceProvider,
                Status = exclusion == Exclusion.LockedAccount ? AccountStatus.Locked : AccountStatus.Active,
                MustChangePassword = exclusion == Exclusion.MustChangePassword,
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            provider.AssignAccount(user);
        }

        db.ServiceProviders.Add(provider);
        var poi = PointOfInterest.Create(PoiCategory.Create(category, null), name + " Place", latitude, longitude, 1, Now.AddDays(-30));
        db.PointsOfInterest.Add(poi);
        await db.SaveChangesAsync();
        if (exclusion == Exclusion.InactivePoi)
        {
            poi.TryDeactivate(Now);
            await db.SaveChangesAsync();
        }

        var service = CommercialService.Create(
            provider, category, name, 500_000m,
            category == CommercialService.CategoryHotel ? CommercialService.PriceUnitPerNight : CommercialService.PriceUnitPerDay,
            exclusion == Exclusion.UnavailableService ? CommercialService.AvailabilityUnavailable : CommercialService.AvailabilityAvailable,
            "VND", priceIncludesTax: true, refundableDepositAmount: null, coverImageUrl: null, attributesJson: null,
            lastUpdatedAtUtc: Now.AddDays(-30), poiId: exclusion == Exclusion.NoPoi ? null : poi.Id);
        db.CommercialServices.Add(service);
        await db.SaveChangesAsync();
        return service;
    }
}