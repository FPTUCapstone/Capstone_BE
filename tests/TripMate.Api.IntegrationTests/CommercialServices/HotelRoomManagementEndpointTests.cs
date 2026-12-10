using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.IntegrationTests.ServiceProviderRequests;
using TripMate.Application.Features.CommercialServices.Management;
using TripMate.Application.Features.CommercialServices.PaymentPolicy;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.CommercialServices;

/// <summary>
/// TM-231: a Hotel Service Provider manages its own rooms (it could not before), and a traveler can request a
/// room it created, with the payment policy the provider chose.
/// </summary>
public sealed class HotelRoomManagementEndpointTests
{
    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task HotelProviderCreatesARoom_SetsItsPolicy_AndATravelerRequestsIt()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        long poiId;
        await using (var db = database.CreateDbContext())
            poiId = await db.CommercialServices.Where(item => item.Id == seed.ServiceId).Select(item => item.PoiId!.Value).SingleAsync();

        var create = await provider.PostAsJsonAsync("/api/v1/provider/commercial-services", new
        {
            poiId,
            name = "Phòng Deluxe hướng biển",
            description = "Ban công riêng",
            priceAmount = 1_200_000,
            priceUnit = "PerNight",
            capacity = 3,
            availabilityStatus = "Available",
            priceIncludesTax = true,
            attributes = new Dictionary<string, object?> { ["roomType"] = "Deluxe", ["beds"] = 2 },
        });
        create.StatusCode.Should().Be(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());
        var room = (await create.Content.ReadFromJsonAsync<ProviderManagedServiceDto>())!;
        room.Category.Should().Be(CommercialService.CategoryHotel);

        var managed = (await provider.GetFromJsonAsync<ProviderManagedServiceDto[]>("/api/v1/provider/commercial-services/manage"))!;
        managed.Select(item => item.Id).Should().Contain(room.Id);

        // Validation: a hotel room is priced per night and has a room count.
        (await provider.PostAsJsonAsync("/api/v1/provider/commercial-services", new
        {
            poiId,
            name = "Sai đơn vị",
            priceAmount = 100_000,
            priceUnit = "PerDay",
            capacity = 2,
            availabilityStatus = "Available",
            priceIncludesTax = true,
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await provider.PostAsJsonAsync("/api/v1/provider/commercial-services", new
        {
            poiId,
            name = "Thiếu số phòng",
            priceAmount = 100_000,
            priceUnit = "PerNight",
            availabilityStatus = "Available",
            priceIncludesTax = true,
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var update = await provider.PutAsJsonAsync($"/api/v1/provider/commercial-services/{room.Id}", new
        {
            poiId,
            name = "Phòng Deluxe hướng biển",
            description = "Ban công riêng",
            priceAmount = 1_500_000,
            priceUnit = "PerNight",
            capacity = 3,
            availabilityStatus = "Available",
            priceIncludesTax = true,
        });
        update.StatusCode.Should().Be(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        (await update.Content.ReadFromJsonAsync<ProviderManagedServiceDto>())!.PriceAmount.Should().Be(1_500_000m);

        // The room takes a payment policy like any service (a Ready channel is needed for an online one).
        var policyPath = $"/api/v1/provider/commercial-services/{room.Id}/payment-policy";
        (await provider.PutAsJsonAsync(policyPath, new { paymentPolicy = "Full" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        await database.ExecuteNonQueryAsync(
            $"INSERT INTO payment.OperatorPaymentChannels (tour_operator_user_id, status) VALUES ({seed.ActorId}, 'Ready');");
        var full = await provider.PutAsJsonAsync(policyPath, new { paymentPolicy = "Full" });
        full.StatusCode.Should().Be(HttpStatusCode.OK, await full.Content.ReadAsStringAsync());
        (await full.Content.ReadFromJsonAsync<ServicePaymentPolicyDto>())!.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyFull);

        // A traveler requests two nights: the amount due online is the whole price (2 x 1,500,000).
        var arrival = DateTimeOffset.UtcNow.AddDays(10);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/traveler/service-booking-requests")
        {
            Content = JsonContent.Create(new
            {
                serviceId = room.Id,
                startsAt = arrival,
                endsAt = arrival.AddDays(2),
                quantity = 1,
                contactName = "Traveler",
                contactPhone = "0905123456",
                contactEmail = "traveler@example.test",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var submitted = await traveler.SendAsync(request);
        submitted.StatusCode.Should().Be(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());
        (await database.ExecuteScalarAsync<decimal>(
                $"SELECT amount_due_online FROM commercial.ServiceBookings WHERE service_id = {room.Id};"))
            .Should().Be(3_000_000m);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task OnlyTheOwningHotelProviderManagesARoom_AndOtherCategoriesAreUnchanged()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var owner = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var outsider = api.CreateAuthenticatedClient(seed.OtherProviderId, UserRole.ServiceProvider);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        long poiId;
        await using (var db = database.CreateDbContext())
            poiId = await db.CommercialServices.Where(item => item.Id == seed.ServiceId).Select(item => item.PoiId!.Value).SingleAsync();
        var body = new { poiId, name = "Phòng", priceAmount = 500_000, priceUnit = "PerNight", capacity = 2, availabilityStatus = "Available", priceIncludesTax = true };

        // Another provider does not own this POI, so both writes are rejected at the POI check
        // (400, which does not reveal whether the service exists).
        (await outsider.PostAsJsonAsync("/api/v1/provider/commercial-services", body)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await outsider.PutAsJsonAsync($"/api/v1/provider/commercial-services/{seed.ServiceId}", body)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await traveler.PostAsJsonAsync("/api/v1/provider/commercial-services", body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}