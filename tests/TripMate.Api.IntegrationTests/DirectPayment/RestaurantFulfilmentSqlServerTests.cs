using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.IntegrationTests.ServiceProviderRequests;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.DirectPayment;

/// <summary>
/// Restaurant reservations on SQL Server through HTTP: the table is held for two hours, the service record runs
/// seat → bill → agree, a prepaid set menu billed lower is refunded, and concurrent accepts never overbook.
/// </summary>
public sealed class RestaurantFulfilmentSqlServerTests
{
    private const string Requests = "/api/v1/traveler/service-booking-requests";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task PrepaidSetMenu_BilledLower_CompletesOnTheBill_AndRefundsTheExcess()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await ServicePaymentFlowHelpers.PrepareAsync(api, database, seed, "Full", null, slotQuantity: 10);
        await database.ExecuteNonQueryAsync(
            $"UPDATE commercial.Services SET price_amount = 200000 WHERE service_id = {seed.ServiceId};");
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);

        var bookingId = await SubmitAsync(traveler, seed.ServiceId, start, quantity: 4);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT DATEDIFF(minute, start_datetime, end_datetime) FROM commercial.ServiceBookings WHERE service_booking_id = {bookingId};"))
            .Should().Be(120, "an open-ended restaurant request holds the table for two hours");
        await AcceptAsync(provider, bookingId);
        (await traveler.PostAsync($"{Requests}/{bookingId}/payments", null)).EnsureSuccessStatusCode();
        (await traveler.PostAsync($"{Requests}/{bookingId}/payments/mock-complete", null)).EnsureSuccessStatusCode();

        // The guests arrive: move the reservation to now on the test database.
        await database.ExecuteNonQueryAsync($"""
            UPDATE commercial.ServiceBookings SET start_datetime = DATEADD(minute, -5, SYSUTCDATETIME()),
                end_datetime = DATEADD(minute, 115, SYSUTCDATETIME()) WHERE service_booking_id = {bookingId};
            """);
        (await UseAsync(provider, "provider", bookingId, "seat", "3 khách, bàn 7", 0)).Should().Be(HttpStatusCode.OK);
        (await UseAsync(provider, "provider", bookingId, "bill", "Thiếu 1 khách, 3 suất", 600_000))
            .Should().Be(HttpStatusCode.OK);
        (await UseAsync(traveler, "traveler", bookingId, "noshow", "không được phép", 0))
            .Should().NotBe(HttpStatusCode.OK, "only the provider records a no-show");
        (await UseAsync(traveler, "traveler", bookingId, "agree", null, 0)).Should().Be(HttpStatusCode.OK);

        await using var db = database.CreateDbContext();
        var booking = await db.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == bookingId);
        booking.Status.Should().Be(ServiceBooking.Completed);
        booking.AmountPaid.Should().Be(800_000);
        booking.ActualAmount.Should().Be(600_000);
        booking.CommissionAmount.Should().Be(60_000);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        booking.RefundAmount.Should().Be(200_000);
        booking.ReadUse()!.Bill.Should().Be(600_000);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM dbo.AuditLogs WHERE affected_entity_id = {bookingId} AND action_type = 'ServiceUse';"))
            .Should().Be(3);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ConcurrentAccepts_OfOverlappingReservations_NeverExceedTheSeats()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await ServicePaymentFlowHelpers.PrepareAsync(api, database, seed, "PayAtVenue", null, slotQuantity: 4);
        await database.ExecuteNonQueryAsync($"""
            INSERT INTO commercial.ServiceAvailability (service_id, starts_at, quantity)
            VALUES ({seed.ServiceId}, '{start.AddHours(1).UtcDateTime:yyyy-MM-ddTHH:mm:ss}', 4);
            """);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        var first = await SubmitAsync(traveler, seed.ServiceId, start, quantity: 3);
        var second = await SubmitAsync(traveler, seed.ServiceId, start.AddHours(1), quantity: 3);

        var results = await Task.WhenAll(AcceptAsync(provider, first, ensure: false), AcceptAsync(provider, second, ensure: false));

        results.Count(status => status == HttpStatusCode.OK).Should().Be(1);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM commercial.ServiceBookings WHERE service_id = {seed.ServiceId} AND status = 'Confirmed';"))
            .Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task RejectionWithSuggestedTime_AcceptedOnce_BecomesAConfirmedBooking_AndDeclineCloses()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await ServicePaymentFlowHelpers.PrepareAsync(api, database, seed, "PayAtVenue", null, slotQuantity: 6);
        var later = start.AddHours(2);
        await database.ExecuteNonQueryAsync($"""
            INSERT INTO commercial.ServiceAvailability (service_id, starts_at, quantity)
            VALUES ({seed.ServiceId}, '{later.UtcDateTime:yyyy-MM-ddTHH:mm:ss}', 6);
            """);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        var first = await SubmitAsync(traveler, seed.ServiceId, start, quantity: 4);

        (await RejectAsync(provider, first, later.AddMinutes(30))).Should().NotBe(HttpStatusCode.OK,
            "an unpublished time cannot be suggested");
        (await RejectAsync(provider, first, later)).Should().Be(HttpStatusCode.OK);
        var rejected = await traveler.GetFromJsonAsync<TravelerServiceBooking>($"{Requests}/{first}");
        rejected!.Status.Should().Be(ServiceBooking.Rejected);
        rejected.SuggestedStartAtUtc.Should().Be(later);

        var key = Guid.NewGuid();
        var accepted = await AnswerAsync(traveler, first, "accept", key);
        var replay = await AnswerAsync(traveler, first, "accept", key);
        (await AnswerAsync(traveler, first, "accept", Guid.NewGuid())).StatusCode.Should().NotBe(HttpStatusCode.OK);

        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        var created = (await accepted.Content.ReadFromJsonAsync<CommercialServiceSubmission>())!;
        (await replay.Content.ReadFromJsonAsync<CommercialServiceSubmission>())!.Id.Should().Be(created.Id);
        created.Status.Should().Be(ServiceBooking.Confirmed);
        await using (var db = database.CreateDbContext())
        {
            var booking = await db.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == created.Id);
            booking.StartAtUtc.Should().Be(later);
            booking.EndAtUtc.Should().Be(later.AddHours(2));
            booking.Quantity.Should().Be(4);
            booking.RespondedByUserId.Should().Be(seed.ActorId);
            (await db.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == first)).SuggestedStartAtUtc.Should().BeNull();
        }

        var second = await SubmitAsync(traveler, seed.ServiceId, start, quantity: 2);
        (await RejectAsync(provider, second, later)).Should().Be(HttpStatusCode.OK);
        (await AnswerAsync(traveler, second, "decline", Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.OK);
        (await AnswerAsync(traveler, second, "accept", Guid.NewGuid())).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM commercial.ServiceBookings WHERE service_id = {seed.ServiceId} AND status = 'Confirmed';"))
            .Should().Be(1);
    }

    private static async Task<HttpStatusCode> RejectAsync(HttpClient provider, long bookingId, DateTimeOffset suggested)
    {
        var detail = await provider.GetFromJsonAsync<ProviderRequestDetail>($"/api/v1/provider/service-booking-requests/{bookingId}");
        using var reject = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/provider/service-booking-requests/{bookingId}/decision")
        {
            Content = JsonContent.Create(new
            {
                decision = ServiceBooking.Rejected,
                reason = "Hết bàn khung giờ này",
                rowVersion = detail!.RowVersion,
                suggestedStartsAt = suggested,
            }),
        };
        reject.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return (await provider.SendAsync(reject)).StatusCode;
    }

    private static async Task<HttpResponseMessage> AnswerAsync(HttpClient traveler, long bookingId, string answer, Guid key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Requests}/{bookingId}/suggestion/{answer}");
        request.Headers.Add("Idempotency-Key", key.ToString());
        return await traveler.SendAsync(request);
    }

    private static async Task<long> SubmitAsync(HttpClient traveler, long serviceId, DateTimeOffset startsAt, int quantity)
    {
        using var submit = new HttpRequestMessage(HttpMethod.Post, Requests)
        {
            Content = JsonContent.Create(new
            {
                serviceId,
                startsAt,
                quantity,
                contactName = "Traveler",
                contactPhone = "0905123456",
                contactEmail = "traveler@example.test",
            }),
        };
        submit.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await traveler.SendAsync(submit);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<Receipt>())!.Id;
    }

    private static async Task<HttpStatusCode> AcceptAsync(HttpClient provider, long bookingId, bool ensure = true)
    {
        var detail = await provider.GetFromJsonAsync<ProviderRequestDetail>($"/api/v1/provider/service-booking-requests/{bookingId}");
        detail!.ServiceCategory.Should().Be(CommercialService.CategoryRestaurant);
        using var accept = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/provider/service-booking-requests/{bookingId}/decision")
        {
            Content = JsonContent.Create(new { decision = ServiceBooking.Confirmed, rowVersion = detail.RowVersion }),
        };
        accept.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await provider.SendAsync(accept);
        if (ensure) response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> UseAsync(HttpClient client, string role, long bookingId, string action,
        string? note, decimal amount)
    {
        var rows = await client.GetFromJsonAsync<UseView[]>($"/api/v1/{role}/service-ops/{bookingId}");
        var response = await client.PostAsJsonAsync($"/api/v1/{role}/service-ops/{bookingId}",
            new { version = rows!.Single().Version, action, note, amount });
        return response.StatusCode;
    }

    private sealed record Receipt(long Id);
}