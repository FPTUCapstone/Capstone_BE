using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.ServiceProviderRequests;

/// <summary>TM-231 plan B6 at the HTTP boundary on SQL Server (spec SB-02, SB-04, §12.2 B4-B6).</summary>
public sealed class Tm231HotelRequestSqlServerTests
{
    private const string SubmitPath = "/api/v1/traveler/service-booking-requests";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Hotel_request_is_stored_with_normalized_stay_and_a_duplicate_is_refused()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        var checkIn = VietnamDate(10).AddHours(9);

        var first = await SubmitAsync(traveler, seed.ServiceId, checkIn, checkIn.AddDays(2));
        var duplicate = await SubmitAsync(traveler, seed.ServiceId, checkIn.AddHours(3), checkIn.AddDays(2));

        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await duplicate.Content.ReadAsStringAsync()).Should().Contain("ServiceBooking.DuplicateActiveRequest");
        var expectedStart = VietnamDate(10).AddHours(14).UtcDateTime;
        var expectedEnd = VietnamDate(12).AddHours(12).UtcDateTime;
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM commercial.ServiceBookings
            WHERE service_id = {seed.ServiceId} AND traveler_user_id = {seed.TravelerId}
              AND start_datetime = '{expectedStart:yyyy-MM-ddTHH:mm:ss}' AND end_datetime = '{expectedEnd:yyyy-MM-ddTHH:mm:ss}'
              AND status = 'PendingConfirmation' AND payment_policy = N'PayAtVenue' AND total_price = 246913.56;
            """)).Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Online_policy_needs_a_ready_channel_and_an_amount_the_gateway_accepts()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database);
        await database.ExecuteNonQueryAsync(
            $"UPDATE commercial.Services SET payment_policy = N'Full', price_amount = 1500 WHERE service_id = {seed.ServiceId};");
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        var checkIn = VietnamDate(10).AddHours(9);

        var noChannel = await SubmitAsync(traveler, seed.ServiceId, checkIn, checkIn.AddDays(1));
        await database.ExecuteNonQueryAsync(
            $"INSERT INTO payment.OperatorPaymentChannels (tour_operator_user_id, status) VALUES ({seed.ActorId}, 'Ready');");
        var tooSmall = await SubmitAsync(traveler, seed.ServiceId, checkIn, checkIn.AddDays(1));
        var payable = await SubmitAsync(traveler, seed.ServiceId, checkIn, checkIn.AddDays(2));

        noChannel.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await noChannel.Content.ReadAsStringAsync()).Should().Contain("ServiceBooking.ChannelNotReady");
        tooSmall.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await tooSmall.Content.ReadAsStringAsync()).Should().Contain("ServiceBooking.AmountTooSmall");
        payable.StatusCode.Should().Be(HttpStatusCode.OK, await payable.Content.ReadAsStringAsync());
        (await database.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM commercial.ServiceBookings
            WHERE service_id = {seed.ServiceId} AND payment_policy = N'Full' AND amount_due_online = 3000;
            """)).Should().Be(1);
    }

    private static DateTimeOffset VietnamDate(int daysFromToday)
    {
        var vietnamNow = DateTimeOffset.UtcNow.ToOffset(ServiceBooking.VietnamOffset);
        return new DateTimeOffset(vietnamNow.Date, ServiceBooking.VietnamOffset).AddDays(daysFromToday);
    }

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, long serviceId, DateTimeOffset startsAt,
        DateTimeOffset endsAt)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, SubmitPath)
        {
            Content = JsonContent.Create(new
            {
                serviceId,
                startsAt,
                endsAt,
                quantity = 1,
                contactName = "Traveler",
                contactPhone = "0905123456",
                contactEmail = "traveler@example.test",
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }
}