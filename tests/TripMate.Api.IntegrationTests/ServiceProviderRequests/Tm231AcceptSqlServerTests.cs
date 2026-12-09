using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.ServiceProviderRequests;

/// <summary>TM-231 plan B7 on SQL Server (spec SB-05, §12.2 B7, B8, B10).</summary>
public sealed class Tm231AcceptSqlServerTests
{
    private const string SubmitPath = "/api/v1/traveler/service-booking-requests";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Two_concurrent_accepts_on_the_last_prepaid_unit_leave_exactly_one_awaiting_payment()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        var start = DateTimeOffset.UtcNow.AddDays(3);
        start = new DateTimeOffset(start.Year, start.Month, start.Day, 5, 0, 0, TimeSpan.Zero);
        await database.ExecuteNonQueryAsync($"""
            UPDATE commercial.Services SET payment_policy = N'Full' WHERE service_id = {seed.ServiceId};
            INSERT INTO payment.OperatorPaymentChannels (tour_operator_user_id, status) VALUES ({seed.ActorId}, 'Ready');
            INSERT INTO commercial.ServiceAvailability (service_id, starts_at, quantity)
                VALUES ({seed.ServiceId}, '{start.UtcDateTime:yyyy-MM-ddTHH:mm:ss}', 1);
            INSERT dbo.Users(role, email, full_name, status) VALUES ('Traveler', N'tm231-b@example.test', N'Traveler B', 'Active');
            """);
        var secondTravelerId = await database.ExecuteScalarAsync<long>(
            "SELECT user_id FROM dbo.Users WHERE email = N'tm231-b@example.test';");
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var travelerA = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var travelerB = api.CreateAuthenticatedClient(secondTravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);

        var first = await SubmitAsync(travelerA, seed.ServiceId, start);
        var second = await SubmitAsync(travelerB, seed.ServiceId, start);
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
        var ids = await Task.WhenAll(IdAsync(first), IdAsync(second));

        using var acceptFirst = await AcceptAsync(provider, ids[0]);
        using var acceptSecond = await AcceptAsync(provider, ids[1]);
        var decisions = await Task.WhenAll(provider.SendAsync(acceptFirst), provider.SendAsync(acceptSecond));

        decisions.Select(response => response.StatusCode).Should().BeEquivalentTo(
            new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM commercial.ServiceBookings
            WHERE service_id = {seed.ServiceId} AND status = 'AwaitingPayment' AND payment_deadline IS NOT NULL;
            """)).Should().Be(1);
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM commercial.ServiceBookings
            WHERE service_id = {seed.ServiceId} AND status = 'PendingConfirmation';
            """)).Should().Be(1);
    }

    private static async Task<long> IdAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<SubmissionReceipt>())!.Id;

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, long serviceId, DateTimeOffset startsAt)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, SubmitPath)
        {
            Content = JsonContent.Create(new
            {
                serviceId,
                startsAt,
                quantity = 1,
                contactName = "Traveler",
                contactPhone = "0905123456",
                contactEmail = "traveler@example.test",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    private static async Task<HttpRequestMessage> AcceptAsync(HttpClient provider, long bookingId)
    {
        var detail = await provider.GetFromJsonAsync<ProviderRequestDetail>(
            $"/api/v1/provider/service-booking-requests/{bookingId}");
        var message = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/provider/service-booking-requests/{bookingId}/decision")
        {
            Content = JsonContent.Create(new { decision = ServiceBooking.Confirmed, rowVersion = detail!.RowVersion }),
        };
        message.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return message;
    }

    private sealed record SubmissionReceipt(long Id);
}