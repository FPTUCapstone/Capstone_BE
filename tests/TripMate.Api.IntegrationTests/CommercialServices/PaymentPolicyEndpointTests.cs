using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.IntegrationTests.ServiceProviderRequests;
using TripMate.Application.Features.CommercialServices.PaymentPolicy;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.CommercialServices;

/// <summary>TM-231 plan B5 at the HTTP boundary (spec §7, §8, §12.2 B2, B9).</summary>
public sealed class PaymentPolicyEndpointTests
{
    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Provider_sets_an_online_policy_only_once_the_channel_is_ready()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        var path = $"/api/v1/provider/commercial-services/{seed.ServiceId}/payment-policy";

        var initial = await provider.GetFromJsonAsync<ServicePaymentPolicyDto>(path);
        initial.Should().Be(new ServicePaymentPolicyDto(seed.ServiceId, CommercialService.PaymentPolicyPayAtVenue, null,
            OperatorPaymentChannel.StatusNotConnected, false));

        var withoutChannel = await provider.PutAsJsonAsync(path, new { paymentPolicy = "Full" });
        withoutChannel.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await withoutChannel.Content.ReadAsStringAsync()).Should().Contain("ServiceBooking.ChannelNotReady");

        (await provider.PutAsJsonAsync(path, new { paymentPolicy = "Deposit", depositPercent = 30 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the percentage deposit is retired");

        await database.ExecuteNonQueryAsync(
            $"INSERT INTO payment.OperatorPaymentChannels (tour_operator_user_id, status) VALUES ({seed.ActorId}, 'Ready');");
        var ready = await provider.PutAsJsonAsync(path, new { paymentPolicy = "Full" });

        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ready.Content.ReadFromJsonAsync<ServicePaymentPolicyDto>()).Should().Be(new ServicePaymentPolicyDto(
            seed.ServiceId, CommercialService.PaymentPolicyFull, null, OperatorPaymentChannel.StatusReady, true));
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM commercial.Services
            WHERE service_id = {seed.ServiceId} AND payment_policy = N'Full' AND deposit_percent IS NULL;
            """)).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Only_the_owning_service_provider_reaches_the_policy()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var path = $"/api/v1/provider/commercial-services/{seed.ServiceId}/payment-policy";
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        // The listing owner of record is not the POI-linked provider who answers requests for it.
        using var listingOwner = api.CreateAuthenticatedClient(seed.OtherProviderId, UserRole.ServiceProvider);

        (await traveler.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await listingOwner.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await listingOwner.PutAsJsonAsync(path, new { paymentPolicy = "PayAtVenue" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}