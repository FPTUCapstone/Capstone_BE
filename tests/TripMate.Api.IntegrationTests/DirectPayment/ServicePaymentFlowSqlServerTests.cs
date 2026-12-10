using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.IntegrationTests.ServiceProviderRequests;
using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.Features.Traveler.Payments.Webhook;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.DirectPayment;

/// <summary>
/// TM-231 plan C5/C6 on SQL Server: request → accept → payment link → payment → Confirmed, through HTTP.
/// The test server runs the Mock payment provider, so links come from the Mock gateway.
/// </summary>
public sealed class ServicePaymentFlowSqlServerTests
{
    private const string Requests = "/api/v1/traveler/service-booking-requests";
    private const string ChecksumKey = "provider-checksum-key";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task DepositRequest_IsPaidWithTheMockLink_AndConfirmedAsDepositPaid()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, policy: "Deposit", percent: 30);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        var bookingId = await SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, start);

        var link = await traveler.PostAsync($"{Requests}/{bookingId}/payments", null);
        var again = await traveler.PostAsync($"{Requests}/{bookingId}/payments", null);
        var paid = await traveler.PostAsync($"{Requests}/{bookingId}/payments/mock-complete", null);
        var detail = await traveler.GetFromJsonAsync<TravelerServiceBooking>($"{Requests}/{bookingId}");

        link.StatusCode.Should().Be(HttpStatusCode.OK, await link.Content.ReadAsStringAsync());
        var created = (await link.Content.ReadFromJsonAsync<ServicePaymentLinkDto>())!;
        created.AmountVnd.Should().Be(37_037);
        (await again.Content.ReadFromJsonAsync<ServicePaymentLinkDto>())!.CheckoutUrl.Should().Be(created.CheckoutUrl);
        paid.StatusCode.Should().Be(HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
        detail!.Status.Should().Be(ServiceBooking.Confirmed);
        detail.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusDepositPaid);
        detail.AmountPaid.Should().Be(37_037m);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM commercial.ServicePaymentAttempts WHERE service_booking_id = {bookingId} AND status = 'Success';"))
            .Should().Be(1);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM dbo.Notifications WHERE user_id = {seed.ActorId} AND type = '{ServicePaymentCompletion.NotificationType}';"))
            .Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ASignedChannelWebhook_ConfirmsAFullPayment_AndAReplayChangesNothing()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, policy: "Full", percent: null);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var payOs = api.CreateClient();
        var bookingId = await SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, start);
        var link = (await (await traveler.PostAsync($"{Requests}/{bookingId}/payments", null))
            .Content.ReadFromJsonAsync<ServicePaymentLinkDto>())!;
        ServicePaymentAttempt attempt;
        await using (var db = database.CreateDbContext())
            attempt = await db.ServicePaymentAttempts.AsNoTracking().SingleAsync(item => item.OrderCode == link.OrderCode);
        var channelId = attempt.ChannelId;
        var payload = Signed(attempt.OrderCode, attempt.AmountVnd, attempt.PaymentLinkId!);

        var first = await payOs.PostAsJsonAsync($"/api/v1/payments/payos/channel/{channelId}/webhook", payload);
        var replay = await payOs.PostAsJsonAsync($"/api/v1/payments/payos/channel/{channelId}/webhook", payload);

        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        replay.StatusCode.Should().Be(HttpStatusCode.OK, await replay.Content.ReadAsStringAsync());
        var detail = await traveler.GetFromJsonAsync<TravelerServiceBooking>($"{Requests}/{bookingId}");
        detail!.Status.Should().Be(ServiceBooking.Confirmed);
        detail.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusPaid);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM dbo.Notifications WHERE related_entity_id = {bookingId} AND type = '{ServicePaymentCompletion.NotificationType}';"))
            .Should().Be(2, "one notice for the traveler and one for the provider, none for the replay");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task APaymentMadeInTime_RacingTheExpiryJob_EndsConfirmedWhicheverRunsFirst()
    {
        // C12: both take the booking lock; the loser re-reads. Job first → PaymentExpired → reinstated by the payment (C9).
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, policy: "Full", percent: null);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        var bookingId = await SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, start);
        var link = (await (await traveler.PostAsync($"{Requests}/{bookingId}/payments", null))
            .Content.ReadFromJsonAsync<ServicePaymentLinkDto>())!;
        var deadline = DateTimeOffset.UtcNow.AddMinutes(-1);
        await database.ExecuteNonQueryAsync(
            $"UPDATE commercial.ServiceBookings SET payment_deadline = '{deadline.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffffff}' WHERE service_booking_id = {bookingId};");
        string linkId;
        await using (var db = database.CreateDbContext())
            linkId = (await db.ServicePaymentAttempts.AsNoTracking().SingleAsync(item => item.OrderCode == link.OrderCode)).PaymentLinkId!;

        using var jobScope = api.Services.CreateScope();
        using var paymentScope = api.Services.CreateScope();
        var job = jobScope.ServiceProvider.GetRequiredService<ServiceRequestLifecycleProcessor>();
        var completion = paymentScope.ServiceProvider.GetRequiredService<ServicePaymentCompletion>();
        var payment = new VerifiedServicePayment(link.OrderCode, link.AmountVnd, linkId, "FT-RACE", deadline.AddMinutes(-5));

        await Task.WhenAll(job.ProcessAsync(default), completion.CompleteAsync(payment, default));

        (await database.ExecuteScalarAsync<string>(
                $"SELECT status FROM commercial.ServiceBookings WHERE service_booking_id = {bookingId};"))
            .Should().Be(ServiceBooking.Confirmed);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM commercial.ServicePaymentAttempts WHERE service_booking_id = {bookingId} AND status = 'Success';"))
            .Should().Be(1);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM dbo.AuditLogs WHERE action_type = '{ServicePaymentCompletion.AuditAction}' AND affected_entity_id = {bookingId};"))
            .Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task AWebhookWithoutABankReference_FallsBackToThePaymentLink_AndStillConfirms()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, policy: "Full", percent: null);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var payOs = api.CreateClient();
        var bookingId = await SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, start);
        var attempt = await LinkAsync(traveler, database, bookingId);

        var response = await payOs.PostAsJsonAsync($"/api/v1/payments/payos/channel/{attempt.ChannelId}/webhook",
            Signed(attempt.OrderCode, attempt.AmountVnd, attempt.PaymentLinkId!, reference: ""));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await traveler.GetFromJsonAsync<TravelerServiceBooking>($"{Requests}/{bookingId}"))!.PaymentStatus
            .Should().Be(ServiceBooking.PaymentStatusPaid);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task AWebhookWithAnOverlongBankReference_IsRejectedNotAServerError_AndNothingChanges()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, policy: "Full", percent: null);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var payOs = api.CreateClient();
        var bookingId = await SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, start);
        var attempt = await LinkAsync(traveler, database, bookingId);

        var response = await payOs.PostAsJsonAsync($"/api/v1/payments/payos/channel/{attempt.ChannelId}/webhook",
            Signed(attempt.OrderCode, attempt.AmountVnd, attempt.PaymentLinkId!, reference: new string('R', 200)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await traveler.GetFromJsonAsync<TravelerServiceBooking>($"{Requests}/{bookingId}"))!.PaymentStatus
            .Should().Be(ServiceBooking.PaymentStatusUnpaid);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ABankReferenceAlreadyUsedByAnotherOrder_IsRejectedNotAServerError()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, policy: "Full", percent: null);
        var second = start.AddDays(1);
        await database.ExecuteNonQueryAsync($"""
            INSERT INTO commercial.ServiceAvailability (service_id, starts_at, quantity)
                VALUES ({seed.ServiceId}, '{second.UtcDateTime:yyyy-MM-ddTHH:mm:ss}', 2);
            """);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var payOs = api.CreateClient();
        var firstBooking = await SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, start);
        var secondBooking = await SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, second);
        var firstAttempt = await LinkAsync(traveler, database, firstBooking);
        var secondAttempt = await LinkAsync(traveler, database, secondBooking);
        (await payOs.PostAsJsonAsync($"/api/v1/payments/payos/channel/{firstAttempt.ChannelId}/webhook",
            Signed(firstAttempt.OrderCode, firstAttempt.AmountVnd, firstAttempt.PaymentLinkId!, reference: "FT-SHARED"))).StatusCode
            .Should().Be(HttpStatusCode.OK);

        var response = await payOs.PostAsJsonAsync($"/api/v1/payments/payos/channel/{secondAttempt.ChannelId}/webhook",
            Signed(secondAttempt.OrderCode, secondAttempt.AmountVnd, secondAttempt.PaymentLinkId!, reference: "FT-SHARED"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await traveler.GetFromJsonAsync<TravelerServiceBooking>($"{Requests}/{secondBooking}"))!.PaymentStatus
            .Should().Be(ServiceBooking.PaymentStatusUnpaid);
    }

    private static async Task<ServicePaymentAttempt> LinkAsync(HttpClient traveler, SqlServerTestDatabase database, long bookingId)
    {
        var link = (await (await traveler.PostAsync($"{Requests}/{bookingId}/payments", null))
            .Content.ReadFromJsonAsync<ServicePaymentLinkDto>())!;
        await using var db = database.CreateDbContext();
        return await db.ServicePaymentAttempts.AsNoTracking().SingleAsync(item => item.OrderCode == link.OrderCode);
    }

    /// <summary>Online policy, a Ready channel with real encrypted credentials, and one slot three days ahead.</summary>
    private static Task<DateTimeOffset> PrepareAsync(TripMateApiFactory api, SqlServerTestDatabase database,
        ServiceProviderRequestSqlServerTests.Seed seed, string policy, int? percent) =>
        ServicePaymentFlowHelpers.PrepareAsync(api, database, seed, policy, percent);

    private static Task<long> SubmitAndAcceptAsync(HttpClient traveler, HttpClient provider, long serviceId,
        DateTimeOffset startsAt) => ServicePaymentFlowHelpers.SubmitAndAcceptAsync(traveler, provider, serviceId, startsAt);

    private static PayOsWebhookPayload Signed(long orderCode, long amount, string paymentLinkId, string reference = "FT26120900001")
    {
        var data = new PayOsWebhookData(orderCode, amount, "TM SB", "0123456789", reference,
            DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd HH:mm:ss"),
            "VND", paymentLinkId, "00", "success");
        var properties = JsonSerializer.SerializeToElement(data).EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal);
        var serialized = string.Join('&', properties.Select(item => $"{item.Name}={item.Value}"));
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(ChecksumKey), Encoding.UTF8.GetBytes(serialized));
        return new("00", "success", data, Convert.ToHexStringLower(signature));
    }
}

/// <summary>Shared set-up for the TM-231 service payment, cancellation and refund integration tests.</summary>
internal static class ServicePaymentFlowHelpers
{
    private const string Requests = "/api/v1/traveler/service-booking-requests";
    private const string ChecksumKey = "provider-checksum-key";

    public static async Task<DateTimeOffset> PrepareAsync(TripMateApiFactory api, SqlServerTestDatabase database,
        ServiceProviderRequestSqlServerTests.Seed seed, string policy, int? percent, int slotQuantity = 2)
    {
        var start = DateTimeOffset.UtcNow.AddDays(3);
        start = new DateTimeOffset(start.Year, start.Month, start.Day, 5, 0, 0, TimeSpan.Zero);
        await using (var db = database.CreateDbContext())
        {
            var protector = api.Services.GetRequiredService<IPaymentCredentialProtector>();
            var now = DateTimeOffset.UtcNow;
            var channel = OperatorPaymentChannel.Create(seed.ActorId, now);
            channel.SetCredentialRefs(protector.Protect("client-id"), protector.Protect("api-key"),
                protector.Protect(ChecksumKey), "0123456789", "PARTNER", "970436", now);
            channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", now);
            db.OperatorPaymentChannels.Add(channel);
            await db.SaveChangesAsync();
        }
        await database.ExecuteNonQueryAsync($"""
            UPDATE commercial.Services SET payment_policy = N'{policy}',
                deposit_percent = {(percent is int value ? value.ToString() : "NULL")}
            WHERE service_id = {seed.ServiceId};
            INSERT INTO commercial.ServiceAvailability (service_id, starts_at, quantity)
                VALUES ({seed.ServiceId}, '{start.UtcDateTime:yyyy-MM-ddTHH:mm:ss}', {slotQuantity});
            """);
        return start;
    }

    public static async Task<long> SubmitAndAcceptAsync(HttpClient traveler, HttpClient provider, long serviceId,
        DateTimeOffset startsAt)
    {
        using var submit = new HttpRequestMessage(HttpMethod.Post, Requests)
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
        submit.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var submitted = await traveler.SendAsync(submit);
        submitted.StatusCode.Should().Be(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());
        var bookingId = (await submitted.Content.ReadFromJsonAsync<Receipt>())!.Id;

        var detail = await provider.GetFromJsonAsync<ProviderRequestDetail>($"/api/v1/provider/service-booking-requests/{bookingId}");
        using var accept = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/provider/service-booking-requests/{bookingId}/decision")
        {
            Content = JsonContent.Create(new { decision = ServiceBooking.Confirmed, rowVersion = detail!.RowVersion }),
        };
        accept.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var accepted = await provider.SendAsync(accept);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        return bookingId;
    }

    private sealed record Receipt(long Id);
}