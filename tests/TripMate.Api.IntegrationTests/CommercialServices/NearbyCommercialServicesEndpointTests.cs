using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.CommercialServices.Nearby;
using TripMate.Application.Features.PointsOfInterest.Detail;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.CommercialServices;

/// <summary>TM-231 spec §12.1 N1, N3, N7 at the HTTP boundary; N4 ordering on real SQL Server.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class NearbyCommercialServicesEndpointTests
{
    private const string Route = "/api/v1/commercial-services/nearby";

    [Fact]
    public async Task Get_Anonymous_ReturnsNearestFirst_WithoutEchoingCallerCoordinates()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await factory.WithDbContextAsync(SeedAsync);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"{Route}?lat=16.0544321&lng=108.2021987&radiusKm=5");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var raw = await response.Content.ReadAsStringAsync();
        // N3: neither the raw nor the rounded caller position is echoed back as a field.
        raw.Should().NotContain("16.0544321").And.NotContain("108.2021987")
            .And.NotContain("\"latitude\"").And.NotContain("\"longitude\"");
        var body = await response.Content.ReadFromJsonAsync<NearbyCommercialServicePageDto>();
        body!.Items.Select(item => item.Id).Should().Equal(seed.NearId, seed.FarId);
        body.Items[0].DistanceKm.Should().BeLessThan(body.Items[1].DistanceKm);
        // N6 (B5b): seeded services keep the default PayAtVenue policy → Request, no deposit.
        raw.Should().Contain("\"bookingMode\":\"Request\"").And.Contain("\"paymentPolicy\":\"PayAtVenue\"")
            .And.Contain("\"depositPercent\":null");
    }

    [Fact]
    public async Task Get_AuthenticatedTraveler_ReceivesTheSamePayloadAsAnonymous()
    {
        await using var factory = new TripMateApiFactory();
        await factory.WithDbContextAsync(SeedAsync);
        using var anonymous = factory.CreateClient();
        using var traveler = factory.CreateAuthenticatedClient(91, UserRole.Traveler);
        var url = $"{Route}?lat=16.054&lng=108.202";

        var anonymousPayload = await (await anonymous.GetAsync(url)).Content.ReadAsStringAsync();
        var travelerPayload = await (await traveler.GetAsync(url)).Content.ReadAsStringAsync();

        travelerPayload.Should().Be(anonymousPayload);
    }

    [Theory]
    [InlineData("lat=91&lng=108")]
    [InlineData("lat=16&lng=-181")]
    [InlineData("lat=16")]
    [InlineData("lng=108")]
    [InlineData("")]
    [InlineData("lat=abc&lng=108")]
    [InlineData("lat=16&lng=108&radiusKm=0")]
    [InlineData("lat=16&lng=108&radiusKm=21")]
    [InlineData("lat=16&lng=108&category=Flight")]
    [InlineData("lat=16&lng=108&pageSize=101")]
    // Contract names are lat/lng (spec §6); the long names are not an alias.
    [InlineData("latitude=16&longitude=108")]
    public async Task Get_InvalidQuery_ReturnsBadRequest(string query)
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"{Route}?{query}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Get_NoMatch_ReturnsEmptyPageNotNotFound()
    {
        await using var factory = new TripMateApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"{Route}?lat=-33.8&lng=151.2");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<NearbyCommercialServicePageDto>();
        body!.TotalCount.Should().Be(0);
        body.Items.Should().BeEmpty();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Get_SqlServer_TranslatesDistanceFilterOrderingAndPaging()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        Seed seed;
        await using (var context = database.CreateDbContext())
            seed = await SeedAsync(context);

        await using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var client = factory.CreateClient();

        var page1 = await client.GetFromJsonAsync<NearbyCommercialServicePageDto>(
            $"{Route}?lat=16.054&lng=108.202&radiusKm=5&page=1&pageSize=1");
        var page2 = await client.GetFromJsonAsync<NearbyCommercialServicePageDto>(
            $"{Route}?lat=16.054&lng=108.202&radiusKm=5&page=2&pageSize=1");

        page1!.TotalCount.Should().Be(2);
        page1.Items.Single().Id.Should().Be(seed.NearId);
        page1.Items.Single().DistanceKm.Should().BeApproximately(0.55m, 0.01m);
        page2!.Items.Single().Id.Should().Be(seed.FarId);
        page2.Items.Single().DistanceKm.Should().BeApproximately(3.32m, 0.01m);
    }

    [Fact]
    public async Task PoiRelated_RestrictsRoomsToThisPoi_AndHidesLockedOwner()
    {
        await using var factory = new TripMateApiFactory();
        var seed = await factory.WithDbContextAsync(SeedAsync);
        var id = await factory.WithDbContextAsync(db =>
            db.PointsOfInterest.Where(p => p.Name == "Near Hotel").Select(p => p.Id).SingleAsync());
        using var client = factory.CreateClient();
        var url = $"/api/v1/pois/{id}/related";
        var result = await client.GetFromJsonAsync<PoiRelatedDto>(url);
        result!.Services.Single().Id.Should().Be(seed.NearId);
        result.HasStay.Should().BeFalse();
        await factory.WithDbContextAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.FullName == "Hotel Owner")).MustChangePassword = true;
            return await db.SaveChangesAsync();
        });
        (await client.GetFromJsonAsync<PoiRelatedDto>(url))!.Services.Should().BeEmpty();
    }

    private static async Task<Seed> SeedAsync(IApplicationDbContext context)
    {
        var owner = new User
        {
            FullName = "Hotel Owner",
            Email = $"{Guid.NewGuid():N}@example.test",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
        };
        context.Users.Add(owner);
        await context.SaveChangesAsync(CancellationToken.None);

        var provider = ServiceProvider.Create("Han River Stays", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
        provider.AssignAccount(owner);
        context.ServiceProviders.Add(provider);
        var category = PoiCategory.Create("Hotel", null);
        var nearPoi = PointOfInterest.Create(category, "Near Hotel", 16.059m, 108.202m, owner.Id, DateTimeOffset.UtcNow.AddDays(-1));
        var farPoi = PointOfInterest.Create(category, "Far Hotel", 16.084m, 108.202m, owner.Id, DateTimeOffset.UtcNow.AddDays(-1));
        var outsidePoi = PointOfInterest.Create(category, "Outside Hotel", 16.114m, 108.202m, owner.Id, DateTimeOffset.UtcNow.AddDays(-1));
        context.PointsOfInterest.AddRange(nearPoi, farPoi, outsidePoi);
        await context.SaveChangesAsync(CancellationToken.None);

        CommercialService Room(string name, PointOfInterest poi) => CommercialService.Create(
            provider, CommercialService.CategoryHotel, name, 800_000m, CommercialService.PriceUnitPerNight,
            CommercialService.AvailabilityAvailable, "VND", priceIncludesTax: true, refundableDepositAmount: null,
            coverImageUrl: null, attributesJson: null, lastUpdatedAtUtc: DateTimeOffset.UtcNow, poiId: poi.Id);
        var near = Room("Near Deluxe", nearPoi);
        var far = Room("Far Deluxe", farPoi);
        context.CommercialServices.AddRange(near, far, Room("Outside Deluxe", outsidePoi));
        await context.SaveChangesAsync(CancellationToken.None);
        return new Seed(near.Id, far.Id);
    }

    private sealed record Seed(long NearId, long FarId);
}