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



public sealed class NextServiceHostTests
{
    [Fact]
    public async Task NextHost()
    {
        var folder = Environment.GetEnvironmentVariable("TRIPMATE_NEXT_FIXTURE");
        if (string.IsNullOrEmpty(folder)) return;
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var api = new TripMateApiFactory(ApiTestAuthenticationMode.JwtBearer, database.ConnectionString,
            ["http://127.0.0.1:3317"]);
        api.UseKestrel(o => o.Listen(IPAddress.Loopback, 5317));
        api.StartServer();
        var staff = await AddStaffAsync(database);
        var hasher = api.Services.GetRequiredService<TripMate.Application.Common.Interfaces.IPasswordHasherService>();
        var hash = hasher.Hash(Environment.GetEnvironmentVariable("NEXT_UAT_PASSWORD")!);
        var fixtures = new List<object>();
        foreach (var category in new[] { "Vehicle", "Hotel" })
        {
            var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false, categoryName: category);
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

            foreach (var u in await db.Users.Where(x => x.Id == staff || x.Id == seed.ActorId || x.Id == seed.TravelerId || x.Id == seed.OtherProviderId).ToListAsync())
            {
                if (u.Id != staff) u.Email = category.ToLowerInvariant() + "-" + u.Email;
                u.PasswordHash = hash;
                u.EmailVerifiedAtUtc = DateTimeOffset.UtcNow;
            }
            await db.SaveChangesAsync();
            if (category == "Vehicle" && Environment.GetEnvironmentVariable("TRIPMATE_NEXT_OUTCOMES") == "1")
            {
                var today = ServiceBooking.VietnamDate(DateTimeOffset.UtcNow);
                var submitted = ServiceBooking.VietnamDateAt(today.AddDays(-10), new TimeOnly(9, 0));
                ServiceBooking Confirmed(int start, int end)
                {
                    var booking = ServiceBooking.CreatePendingRequest(seed.TravelerId, seed.ServiceId,
                        ServiceBooking.VietnamDateAt(today.AddDays(start), new TimeOnly(9, 0)),
                        ServiceBooking.VietnamDateAt(today.AddDays(end), new TimeOnly(12, 0)), 1, 600_000, submitted);
                    booking.TryDecide(ServiceBooking.Confirmed, null, seed.ActorId, submitted).Should().BeTrue();
                    return booking;
                }

                var upcoming = Confirmed(1, 3);
                var ongoing = Confirmed(-5, 2);
                var returned = Confirmed(-7, -1);
                var handover = Confirmed(-6, -1);
                handover.PlanUse(await db.CommercialServices.SingleAsync(s => s.Id == seed.ServiceId));
                db.ServiceBookings.AddRange(upcoming, ongoing, returned, handover);
                await db.SaveChangesAsync();
                await File.WriteAllTextAsync(Path.Combine(folder, "outcomes.json"), System.Text.Json.JsonSerializer.Serialize(
                    new { upcoming = upcoming.Id, ongoing = ongoing.Id, returned = returned.Id, handover = handover.Id }));
            }

            fixtures.Add(new { category, service = seed.ServiceId, poi, day = start.ToString("yyyy-MM-dd") });
        }
        string PathFor(string name) => Path.Combine(folder, name);
        await File.WriteAllTextAsync(PathFor("fixture.json"), System.Text.Json.JsonSerializer.Serialize(fixtures));
        using var timeout = new CancellationTokenSource(TimeSpan.FromHours(2));
        while (!File.Exists(PathFor("done")))
        {
            await Task.Delay(250, timeout.Token);
            if (!File.Exists(PathFor("request"))) continue;
            var parts = (await File.ReadAllTextAsync(PathFor("request"))).Split(',');
            File.Delete(PathFor("request"));
            var id = long.Parse(parts[1]);
            if (parts[0] == "arrival")
                await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET start_datetime=DATEADD(minute,-5,SYSUTCDATETIME()),end_datetime=DATEADD(day,1,SYSUTCDATETIME()) WHERE service_booking_id={id}");
            else if (parts[0] == "check")
            {
                await using var context = database.CreateDbContext();
                var b = await context.ServiceBookings.SingleAsync(x => x.Id == id);
                await File.WriteAllTextAsync(PathFor("result"), System.Text.Json.JsonSerializer.Serialize(new { b.Status, b.TotalPrice, b.ActualAmount, b.RefundStatus, b.RefundSettled, b.NeedsReview, b.AmountPaid, b.PaymentPolicy, Use = b.ReadUse() }));
            }
            else
            {
                var policy = parts[0];
                policy.Should().BeOneOf("Full", "Deposit", "PayAtVenue");
                var day = DateOnly.ParseExact(parts[2], "yyyy-MM-dd");
                await database.ExecuteNonQueryAsync($"""
                    UPDATE commercial.Services SET payment_policy='{policy}', deposit_percent={(policy == "Deposit" ? "30" : "NULL")} WHERE service_id={id};
                    IF NOT EXISTS(SELECT 1 FROM commercial.ServiceAvailability WHERE service_id={id} AND starts_at='{day:yyyy-MM-dd}T05:00:00')
                      INSERT INTO commercial.ServiceAvailability(service_id,starts_at,quantity) VALUES ({id},'{day:yyyy-MM-dd}T05:00:00',2);
                    """);
            }
            await File.WriteAllTextAsync(PathFor("ack"), parts[3]);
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