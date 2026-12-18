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


internal sealed class RolesBrowserFactAttribute : FactAttribute
{
    public RolesBrowserFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRIPMATE_SQLSERVER_TEST_CONNECTION"))
            || !File.Exists(Environment.GetEnvironmentVariable("TRIPMATE_ROLES_UAT")))
            Skip = "Requires a disposable SQL Server test database and TRIPMATE_ROLES_UAT.";
    }
}

public sealed class ServiceRolesBrowserTests
{
    [RolesBrowserFact]
    public async Task VehicleRoles() => await Run("Vehicle");
    [RolesBrowserFact]
    public async Task HotelRoles() => await Run("Hotel");

    private static async Task Run(string category)
    {
        var script = Environment.GetEnvironmentVariable("TRIPMATE_ROLES_UAT")!;
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false, categoryName: category);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var staff = api.CreateAuthenticatedClient(await AddStaffAsync(database), UserRole.Staff);
        var start = await ServicePaymentFlowHelpers.PrepareAsync(api, database, seed, "Deposit", 30);
        var hotel = category == "Hotel";
        await using var db = database.CreateDbContext();
        var poi = (await db.CommercialServices.SingleAsync(s => s.Id == seed.ServiceId)).PoiId!.Value;
        var owner = (await db.ServiceProviders.SingleAsync(p => p.UserId == seed.ActorId)).Id;
        await database.ExecuteNonQueryAsync($"""
            UPDATE commercial.Services SET provider_id={owner}, name=N'{(hotel ? "Phòng đôi UAT" : "Vision UAT")}',
            price_unit='{(hotel ? "PerNight" : "PerDay")}',price_amount=200000,
            refundable_deposit_amount={(hotel ? "NULL" : "500000")}, fulfilment_location_label=N'Quầy A',
            pickup_or_arrival_instructions=N'Xuất trình mã tại quầy A' WHERE service_id={seed.ServiceId};
            """);
        if (hotel)
        {
            var listing = new StayListing(poi);
            listing.Update("UAT", true, true);
            db.Set<StayListing>().Add(listing);
            await db.SaveChangesAsync();
        }
        var operations = Environment.GetEnvironmentVariable("TRIPMATE_OPERATIONS") == "1";
        var policies = (Environment.GetEnvironmentVariable("UAT_POLICIES") ?? "Deposit,Full,PayAtVenue").Split(',');
        for (var index = 0; index < policies.Length; ++index)
        {
            var policy = policies[index];
            policy.Should().BeOneOf("Full", "Deposit", "PayAtVenue");
            var day = start.AddDays(index * 3);
            await database.ExecuteNonQueryAsync($"""
                UPDATE commercial.Services SET payment_policy='{policy}', deposit_percent={(policy == "Deposit" ? "30" : "NULL")} WHERE service_id={seed.ServiceId};
                """);
            if (!hotel && index > 0)
                await database.ExecuteNonQueryAsync($"INSERT INTO commercial.ServiceAvailability(service_id,starts_at,quantity) VALUES ({seed.ServiceId},'{day.UtcDateTime:yyyy-MM-ddTHH:mm:ss}',2)");
            var info = new System.Diagnostics.ProcessStartInfo("node")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            info.ArgumentList.Add(script);
            info.ArgumentList.Add(System.Text.Json.JsonSerializer.Serialize(new { operations, category, policy, poi, service = seed.ServiceId, day = day.ToString("yyyy-MM-dd") }));
            using var process = System.Diagnostics.Process.Start(info)!;
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                while (await process.StandardOutput.ReadLineAsync(timeout.Token) is string line)
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(line);
                    var data = doc.RootElement;
                    var role = data.GetProperty("role").GetString();
                    var path = data.GetProperty("path").GetString()!;
                    path.Should().StartWith("/api/v1/");
                    if (operations && path == "/api/v1/test-arrival")
                    {
                        var id = data.GetProperty("id").GetInt64();
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET start_datetime=DATEADD(minute,-5,SYSUTCDATETIME()),end_datetime=DATEADD(day,1,SYSUTCDATETIME()) WHERE service_booking_id={id}");
                        await process.StandardInput.WriteLineAsync("{}");
                        continue;
                    }
                    var client = role == "provider" ? provider : role == "staff" ? staff : traveler;
                    var body = data.GetProperty("body").GetString();
                    using var req = new HttpRequestMessage(new HttpMethod(data.GetProperty("method").GetString()!), path);
                    if (!string.IsNullOrWhiteSpace(body)) req.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
                    if (data.TryGetProperty("key", out var key)) req.Headers.Add("Idempotency-Key", key.GetString());
                    var res = await client.SendAsync(req, timeout.Token);
                    var text = await res.Content.ReadAsStringAsync();
                    await process.StandardInput.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new { status = (int)res.StatusCode, text }));
                }
                await process.WaitForExitAsync(timeout.Token);
                process.ExitCode.Should().Be(0, "{0}", await error);
                var final = await db.ServiceBookings.AsNoTracking().Where(b => b.ServiceId == seed.ServiceId).OrderByDescending(b => b.Id).FirstAsync();
                if (operations)
                {
                    final.Status.Should().Be("Completed");
                    final.ActualAmount.Should().Be(final.TotalPrice);
                    final.NeedsReview.Should().BeFalse();
                    var use = final.ReadUse()!;
                    use.Stage.Should().Be("Resolved");
                    use.Balance.Should().Be(final.TotalPrice - final.AmountPaid);
                    use.Deduction.Should().Be(hotel || policy == "Full" ? 0 : 50000);
                    continue;
                }
                final.Status.Should().Be("Cancelled");
                final.PaymentPolicy.Should().Be(policy);
                final.CancelledBy.Should().Be(policy == "Full" ? "Provider" : "Traveler");
                final.RefundStatus.Should().Be(policy == "PayAtVenue" ? "None" : "Completed");
                final.RefundSettled.Should().Be(policy == "PayAtVenue" ? 0 : policy == "Full" ? final.TotalPrice : decimal.Floor(final.TotalPrice * 0.3m));
            }
            finally { if (!process.HasExited) process.Kill(true); }
        }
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

}