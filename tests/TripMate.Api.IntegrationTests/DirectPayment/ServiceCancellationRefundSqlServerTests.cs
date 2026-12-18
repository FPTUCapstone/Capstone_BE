using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.IntegrationTests.ServiceProviderRequests;
using TripMate.Application.Features.Admin.ServiceRefunds;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.DirectPayment;

/// <summary>
/// TM-231 plan D2–D5 on SQL Server, through HTTP: pay (Mock provider), cancel, the refund owed by the provider,
/// its confirmation with a transfer reference, and the Staff list.
/// </summary>
public sealed class ServiceCancellationRefundSqlServerTests
{
    private const string Requests = "/api/v1/traveler/service-booking-requests";
    private const string ProviderRequests = "/api/v1/provider/service-booking-requests";

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TravelerCancelOfAPaidDepositBooking_RefundsInFull_UntilTheProviderConfirmsIt()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, "Deposit", 30);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        var staffId = await AddStaffAsync(database);
        using var staff = api.CreateAuthenticatedClient(staffId, UserRole.Staff);
        var bookingId = await SubmitAcceptAndPayAsync(traveler, provider, seed.ServiceId, start);

        var cancelled = await traveler.PostAsync($"{Requests}/{bookingId}/cancel", null);

        cancelled.StatusCode.Should().Be(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        var receipt = (await cancelled.Content.ReadFromJsonAsync<CommercialServiceSubmission>())!;
        receipt.Status.Should().Be(ServiceBooking.Cancelled);
        receipt.RefundAmount.Should().Be(37_037m, "three days of notice refunds the whole deposit");
        receipt.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        var providerView = (await provider.GetFromJsonAsync<ProviderRequestDetail>($"{ProviderRequests}/{bookingId}"))!;
        providerView.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        providerView.CancelledBy.Should().Be(ServiceBooking.CancelledByTraveler);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM dbo.Notifications WHERE user_id = {seed.ActorId} AND related_entity_id = {bookingId} AND title = N'Khách đã hủy đặt dịch vụ';"))
            .Should().Be(1);

        // D5: Staff see it, with no traveler contact data.
        var pending = await staff.GetAsync("/api/v1/admin/service-bookings/refunds?olderThanDays=0");
        pending.StatusCode.Should().Be(HttpStatusCode.OK, await pending.Content.ReadAsStringAsync());
        var page = (await pending.Content.ReadFromJsonAsync<PendingServiceRefundPage>())!;
        page.Items.Should().ContainSingle(item => item.BookingId == bookingId && item.RefundAmount == 37_037m);
        (await pending.Content.ReadAsStringAsync()).Should().NotContain("traveler@example.test");
        (await provider.GetAsync("/api/v1/admin/service-bookings/refunds")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await traveler.GetAsync("/api/v1/admin/service-bookings/refunds")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // D4: only the owning provider confirms, and the same reference can be repeated.
        using var foreign = api.CreateAuthenticatedClient(seed.OtherProviderId, UserRole.ServiceProvider);
        (await Post(foreign, $"{ProviderRequests}/{bookingId}/refund-confirmation",
            new { reference = "FT-1", rowVersion = providerView.RowVersion })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var confirmed = await Post(provider, $"{ProviderRequests}/{bookingId}/refund-confirmation",
            new { reference = "FT2612090001", rowVersion = providerView.RowVersion });
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        var after = (await provider.GetFromJsonAsync<ProviderRequestDetail>($"{ProviderRequests}/{bookingId}"))!;
        after.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        (await Post(provider, $"{ProviderRequests}/{bookingId}/refund-confirmation",
            new { reference = "FT2612090001", rowVersion = after.RowVersion })).StatusCode.Should().Be(HttpStatusCode.OK);
        var other = await Post(provider, $"{ProviderRequests}/{bookingId}/refund-confirmation",
            new { reference = "FT-OTHER", rowVersion = after.RowVersion });
        other.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await other.Content.ReadAsStringAsync()).Should().Contain(CommercialServiceErrorCodesRefundNotPending);
        var reviewUrl = $"/api/v1/traveler/service-booking-requests/{bookingId}/refund-review";
        var dispute = new { decision = "dispute", version = after.RowVersion };
        (await traveler.PostAsJsonAsync(reviewUrl, new { decision = "verified", version = after.RowVersion }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await traveler.PostAsJsonAsync(reviewUrl, dispute)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await traveler.PostAsJsonAsync(reviewUrl, dispute)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var queue = (await staff.GetFromJsonAsync<PendingServiceRefundPage>("/api/v1/admin/service-bookings/refunds"))!;
        var disputed = queue.Items.Single(item => item.BookingId == bookingId);
        disputed.ProviderName.Should().Be("Linked provider");
        disputed.RefundDisputedAt.Should().NotBeNull();
        var resolution = new { decision = "verified", version = disputed.RefundVersion, evidence = "Bank trace FT2612090001" };
        (await staff.PostAsJsonAsync($"/api/v1/admin/service-bookings/refunds/{bookingId}/review", resolution))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var emptied = (await staff.GetFromJsonAsync<PendingServiceRefundPage>("/api/v1/admin/service-bookings/refunds"))!;
        emptied.Items.Should().NotContain(item => item.BookingId == bookingId);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM dbo.Notifications WHERE user_id = {seed.TravelerId} AND related_entity_id = {bookingId} AND title = N'Kiểm tra khoản hoàn dịch vụ';"))
            .Should().Be(1);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM dbo.AuditLogs WHERE affected_entity_id = {bookingId} AND action_type IN ('{ProviderRequestEvents.CancelActionType}', '{ProviderRequestEvents.RefundActionType}');"))
            .Should().Be(2);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ProviderCancelOfAPaidBooking_RefundsInFull_AndFreesTheSlot()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, "Full", null, slotQuantity: 1);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        var bookingId = await SubmitAcceptAndPayAsync(traveler, provider, seed.ServiceId, start);
        var detail = (await provider.GetFromJsonAsync<ProviderRequestDetail>($"{ProviderRequests}/{bookingId}"))!;

        var noReason = await Post(provider, $"{ProviderRequests}/{bookingId}/cancel", new { reason = " ", rowVersion = detail.RowVersion });
        var cancelled = await Post(provider, $"{ProviderRequests}/{bookingId}/cancel",
            new { reason = "Nhà hàng đóng cửa đột xuất", rowVersion = detail.RowVersion });

        noReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        cancelled.StatusCode.Should().Be(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        var result = (await cancelled.Content.ReadFromJsonAsync<ProviderRequestDetail>())!;
        result.Status.Should().Be(ServiceBooking.Cancelled);
        result.CancelledBy.Should().Be(ServiceBooking.CancelledByProvider);
        result.RefundAmount.Should().Be(123_456m);
        result.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        // The cancelled booking no longer holds the only unit: a new request can be accepted on the same slot.
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM commercial.ServiceBookings WHERE service_id = {seed.ServiceId} AND status IN ('Confirmed','AwaitingPayment');"))
            .Should().Be(0);
        var traveler2View = (await traveler.GetFromJsonAsync<TravelerServiceBooking>($"{Requests}/{bookingId}"))!;
        traveler2View.RefundAmount.Should().Be(123_456m);
        (await database.ExecuteScalarAsync<int>(
                $"SELECT COUNT(*) FROM dbo.Notifications WHERE user_id = {seed.TravelerId} AND related_entity_id = {bookingId} AND title = N'Đối tác đã hủy đặt dịch vụ';"))
            .Should().Be(1);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TravelerCancelWhileAwaitingPayment_ClosesTheLink_AndALatePaymentBecomesARefund()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, "Full", null);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        var bookingId = await ServicePaymentFlowHelpers.SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, start);
        var link = (await (await traveler.PostAsync($"{Requests}/{bookingId}/payments", null))
            .Content.ReadFromJsonAsync<ServicePaymentLinkDto>())!;

        var cancelled = await traveler.PostAsync($"{Requests}/{bookingId}/cancel", null);

        cancelled.StatusCode.Should().Be(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        (await cancelled.Content.ReadFromJsonAsync<CommercialServiceSubmission>())!.RefundAmount.Should().Be(0);
        (await database.ExecuteScalarAsync<string>(
                $"SELECT status FROM commercial.ServicePaymentAttempts WHERE service_booking_id = {bookingId};"))
            .Should().Be(ServicePaymentAttempt.Expired);
        // The remote link could still be paid: it is recorded and refunded in full (C10).
        string linkId;
        await using (var db = database.CreateDbContext())
            linkId = (await db.ServicePaymentAttempts.AsNoTracking().SingleAsync(item => item.OrderCode == link.OrderCode)).PaymentLinkId!;
        using var scope = api.Services.CreateScope();
        var completion = scope.ServiceProvider.GetRequiredService<ServicePaymentCompletion>();
        await completion.CompleteAsync(new VerifiedServicePayment(
            link.OrderCode, link.AmountVnd, linkId, "FT-LATE", DateTimeOffset.UtcNow), default);
        var detail = (await traveler.GetFromJsonAsync<TravelerServiceBooking>($"{Requests}/{bookingId}"))!;
        detail.Status.Should().Be(ServiceBooking.Cancelled);
        detail.RefundAmount.Should().Be(link.AmountVnd);
        detail.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task ConfirmationSlip_StaleQuote_Dispute_Retry_AndReceipt()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, "Deposit", 30);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var staff = api.CreateAuthenticatedClient(await AddStaffAsync(database), UserRole.Staff);
        var id = await ServicePaymentFlowHelpers.SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, start);
        var url = $"{Requests}/{id}";
        async Task<TravelerServiceBooking> View(string stage)
        {
            var view = (await traveler.GetFromJsonAsync<TravelerServiceBooking>(url))!;
            view.ProviderName.Should().Be("Linked provider");
            view.ContactName.Should().Be("Traveler");
            view.RefundVersion.Should().NotBeNullOrEmpty();
            if (Environment.GetEnvironmentVariable("TRIPMATE_UAT_OUTPUT") is string output)
                await File.WriteAllTextAsync(Path.Combine(output, stage + ".json"),
                    System.Text.Json.JsonSerializer.Serialize(view, System.Text.Json.JsonSerializerOptions.Web));
            return view;
        }
        async Task Report(string reference)
        {
            var current = (await provider.GetFromJsonAsync<ProviderRequestDetail>($"{ProviderRequests}/{id}"))!;
            var transfer = await Post(provider, $"{ProviderRequests}/{id}/refund-confirmation",
                new { reference, rowVersion = current.RowVersion });
            transfer.StatusCode.Should().Be(HttpStatusCode.OK, await transfer.Content.ReadAsStringAsync());
        }

        (await View("waiting")).Status.Should().Be(ServiceBooking.AwaitingPayment);
        (await traveler.PostAsync($"{url}/payments", null)).EnsureSuccessStatusCode();
        (await traveler.PostAsync($"{url}/payments/mock-complete", null)).EnsureSuccessStatusCode();
        var paid = await View("paid");
        paid.Status.Should().Be(ServiceBooking.Confirmed);
        paid.CancelRefundAmount.Should().Be(37037m);
        (await traveler.PostAsync($"{url}/cancel?expectedRefund=1", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await traveler.PostAsync($"{url}/cancel?expectedRefund=37037", null)).EnsureSuccessStatusCode();
        (await View("cancelled")).RefundStatus.Should().Be("Pending");
        await Report("UAT-01");
        var first = await View("reported");
        first.RefundReported.Should().Be(37037m);
        (await traveler.PostAsJsonAsync(url + "/refund-review", new { decision = "dispute", version = first.RefundVersion })).EnsureSuccessStatusCode();
        var dispute = await View("disputed");
        dispute.RefundDisputedAt.Should().NotBeNull();
        (await staff.PostAsJsonAsync($"/api/v1/admin/service-bookings/refunds/{id}/review",
            new { decision = "retry", version = dispute.RefundVersion, evidence = "UAT bank rejection" })).EnsureSuccessStatusCode();
        (await View("retry")).RefundReference.Should().BeNull();
        await Report("UAT-02");
        var second = await View("second");
        (await traveler.PostAsJsonAsync(url + "/refund-review", new { decision = "received", version = first.RefundVersion }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await traveler.PostAsJsonAsync(url + "/refund-review", new { decision = "received", version = second.RefundVersion })).EnsureSuccessStatusCode();
        var done = await View("received");
        done.RefundStatus.Should().Be("Completed");
        done.RefundSettled.Should().Be(37037m);
        done.RefundReference.Should().Be("UAT-02");
    }

    [SqlServerFact]
    public async Task LiveBrowserAcceptance()
    {
        if (Environment.GetEnvironmentVariable("TRIPMATE_LIVE_UAT") is not string harness) return;
        foreach (var width in new[] { 1366, 390 })
            await BrowserScenario(harness, width);
    }

    private static async Task BrowserScenario(string harness, int width)
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        var start = await PrepareAsync(api, database, seed, "Deposit", 30);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var staff = api.CreateAuthenticatedClient(await AddStaffAsync(database), UserRole.Staff);
        var id = await ServicePaymentFlowHelpers.SubmitAndAcceptAsync(traveler, provider, seed.ServiceId, start);
        var url = $"{Requests}/{id}";
        async Task Report(string reference)
        {
            var current = (await provider.GetFromJsonAsync<ProviderRequestDetail>($"{ProviderRequests}/{id}"))!;
            var transfer = await Post(provider, $"{ProviderRequests}/{id}/refund-confirmation",
                new { reference, rowVersion = current.RowVersion });
            transfer.StatusCode.Should().Be(HttpStatusCode.OK, await transfer.Content.ReadAsStringAsync());
        }


        var startInfo = new System.Diagnostics.ProcessStartInfo("node")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(harness);
        startInfo.ArgumentList.Add(width.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var browser = System.Diagnostics.Process.Start(startInfo)!;
        var error = browser.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            while (await browser.StandardOutput.ReadLineAsync(timeout.Token) is string line)
            {
                using var payload = System.Text.Json.JsonDocument.Parse(line);
                var command = payload.RootElement.GetProperty("action").GetString()!;
                var result = "true";
                if (command == "report") await Report("UAT-01");
                else if (command == "retry")
                {
                    var disputed = (await traveler.GetFromJsonAsync<TravelerServiceBooking>(url))!;
                    disputed.RefundDisputedAt.Should().NotBeNull();
                    (await staff.PostAsJsonAsync($"/api/v1/admin/service-bookings/refunds/{id}/review",
                        new { decision = "retry", version = disputed.RefundVersion, evidence = "UAT bank rejection" })).EnsureSuccessStatusCode();
                    await Report("UAT-02");
                }
                else
                {
                    var parts = command.Split(' ', 2);
                    parts[1].Should().StartWith(Requests);
                    var body = payload.RootElement.GetProperty("body").GetString();
                    var response = parts[0] == "GET" ? await traveler.GetAsync(parts[1]) :
                        await traveler.PostAsync(parts[1], string.IsNullOrEmpty(body) ? null :
                            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
                    result = await response.Content.ReadAsStringAsync();
                    response.IsSuccessStatusCode.Should().BeTrue(command + " " + result);
                }
                await browser.StandardInput.WriteLineAsync(result);
            }
            await browser.WaitForExitAsync(timeout.Token);
            browser.ExitCode.Should().Be(0, await error);
            var final = (await traveler.GetFromJsonAsync<TravelerServiceBooking>(url))!;
            final.RefundSettled.Should().Be(37037m);
            final.RefundStatus.Should().Be("Completed");
        }
        finally
        {
            if (!browser.HasExited) browser.Kill(entireProcessTree: true);
        }
    }

    private const string CommercialServiceErrorCodesRefundNotPending = "ServiceBooking.RefundNotPending";

    private static async Task<HttpResponseMessage> Post(HttpClient client, string url, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private static async Task<long> SubmitAcceptAndPayAsync(HttpClient traveler, HttpClient provider, long serviceId,
        DateTimeOffset start)
    {
        var bookingId = await ServicePaymentFlowHelpers.SubmitAndAcceptAsync(traveler, provider, serviceId, start);
        (await traveler.PostAsync($"{Requests}/{bookingId}/payments", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var paid = await traveler.PostAsync($"{Requests}/{bookingId}/payments/mock-complete", null);
        paid.StatusCode.Should().Be(HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
        return bookingId;
    }

    private static async Task<long> AddStaffAsync(SqlServerTestDatabase database)
    {
        await using var db = database.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var staff = new User
        {
            Role = UserRole.Staff,
            Status = AccountStatus.Active,
            FullName = "Staff",
            Email = "staff-refunds@example.test",
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        db.Users.Add(staff);
        await db.SaveChangesAsync();
        return staff.Id;
    }

    /// <summary>Same set-up as the payment flow tests: a Ready channel, the policy, and a slot three days ahead.</summary>
    private static async Task<DateTimeOffset> PrepareAsync(TripMateApiFactory api, SqlServerTestDatabase database,
        ServiceProviderRequestSqlServerTests.Seed seed, string policy, int? percent, int slotQuantity = 2) =>
        await ServicePaymentFlowHelpers.PrepareAsync(api, database, seed, policy, percent, slotQuantity);
}