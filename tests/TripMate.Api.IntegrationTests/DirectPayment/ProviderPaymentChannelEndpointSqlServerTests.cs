using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.DirectPayment;

/// <summary>TM-231 plan C2: the Service Provider payment-channel routes on SQL Server.</summary>
[Collection(nameof(TripMateApiFactory))]
public sealed class ProviderPaymentChannelEndpointSqlServerTests
{
    private const string ProviderRoute = "/api/v1/provider/payment-channel";
    private const string OperatorRoute = "/api/v1/operator/payment-channel";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ServiceProvider_SubmitsAndReadsItsOwnChannel()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var providerUserId = await SeedActiveProviderAsync(database);
        using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var client = factory.CreateAuthenticatedClient(providerUserId, UserRole.ServiceProvider);

        var submit = await client.PutAsJsonAsync(ProviderRoute, ValidCredentials());
        var read = await client.GetAsync(ProviderRoute);

        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        (await submit.Content.ReadAsStringAsync()).Should().NotContain("provider-secret-api-key");
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await read.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("status").GetString().Should().Be(OperatorPaymentChannel.StatusPendingVerification);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM payment.OperatorPaymentChannels WHERE tour_operator_user_id = {providerUserId};"))
            .Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task EachRole_IsKeptToItsOwnRoute()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var providerUserId = await SeedActiveProviderAsync(database);
        using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var provider = factory.CreateAuthenticatedClient(providerUserId, UserRole.ServiceProvider);
        using var tourOperator = factory.CreateAuthenticatedClient(providerUserId + 1000, UserRole.TourOperator);
        using var traveler = factory.CreateAuthenticatedClient(providerUserId + 2000, UserRole.Traveler);

        (await provider.GetAsync(OperatorRoute)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await tourOperator.GetAsync(ProviderRoute)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await traveler.GetAsync(ProviderRoute)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Administrator_SeesWhichProviderOwnsEachChannel()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var providerUserId = await SeedActiveProviderAsync(database);
        using var factory = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var provider = factory.CreateAuthenticatedClient(providerUserId, UserRole.ServiceProvider);
        using var administrator = factory.CreateAuthenticatedClient(providerUserId + 3000, UserRole.Administrator);
        (await provider.PutAsJsonAsync(ProviderRoute, ValidCredentials())).StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await administrator.GetAsync("/api/v1/admin/operator-payment-channels");

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        var item = (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")[0];
        item.GetProperty("tourOperatorUserId").GetInt64().Should().Be(providerUserId);
        item.GetProperty("operatorName").GetString().Should().Be("Song Han Co");
    }

    private static object ValidCredentials() => new
    {
        clientId = "provider-client-id",
        apiKey = "provider-secret-api-key",
        checksumKey = "provider-checksum-key",
        beneficiaryAccountNumber = "0123456789",
        beneficiaryAccountName = "Khach san Song Han",
        beneficiaryBankCode = "970436",
    };

    private static async Task<long> SeedActiveProviderAsync(SqlServerTestDatabase database)
    {
        await using var db = database.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var user = new User
        {
            Email = $"provider-channel-{Guid.NewGuid():N}@example.com",
            FullName = "Provider Channel Test",
            PasswordHash = "hashed",
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
            CreatedAtUtc = now.AddDays(-10),
            UpdatedAtUtc = now.AddDays(-10),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var provider = ServiceProvider.Create("Song Han Co", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
        provider.AssignAccount(user);
        db.ServiceProviders.Add(provider);
        await db.SaveChangesAsync();
        return user.Id;
    }
}