using System.Globalization;
using System.Net;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.IntegrationTests.ServiceProviderRequests;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.DirectPayment;

/// <summary>
/// Browser UAT host (tools/service-uat): Kestrel on 127.0.0.1:5317 over a throw-away SQL Server database, driven by file
/// commands from the Playwright scripts. Test-only commands move times or insert competing holds on the test database
/// and are logged by the scripts; they never touch a shared or production database.
/// </summary>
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
        var staff = await AddStaffAsync(database, "staff-refunds@example.test");
        var staff2 = await AddStaffAsync(database, "staff-refunds-2@example.test");
        var hasher = api.Services.GetRequiredService<TripMate.Application.Common.Interfaces.IPasswordHasherService>();
        var hash = hasher.Hash(Environment.GetEnvironmentVariable("NEXT_UAT_PASSWORD")!);
        var fixtures = new List<object>();
        var seeds = new Dictionary<long, ServiceProviderRequestSqlServerTests.Seed>();
        foreach (var category in new[] { "Vehicle", "Hotel", "Restaurant" })
        {
            var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false, categoryName: category);
            var start = await ServicePaymentFlowHelpers.PrepareAsync(api, database, seed, "Deposit", 30);
            var hotel = category == "Hotel";
            var restaurant = category == "Restaurant";
            await using var db = database.CreateDbContext();
            var poi = (await db.CommercialServices.SingleAsync(s => s.Id == seed.ServiceId)).PoiId!.Value;
            var owner = (await db.ServiceProviders.SingleAsync(p => p.UserId == seed.ActorId)).Id;
            await database.ExecuteNonQueryAsync($"""
            UPDATE commercial.Services SET provider_id={owner}, name=N'{(hotel ? "Phòng đôi UAT" : restaurant ? "Bàn tối UAT" : "Vision UAT")}',
            price_unit='{(hotel ? "PerNight" : restaurant ? "PerPerson" : "PerDay")}',price_amount=200000,
            refundable_deposit_amount={(hotel || restaurant ? "NULL" : "500000")}, fulfilment_location_label=N'Quầy A',
            pickup_or_arrival_instructions=N'Xuất trình mã tại quầy A' WHERE service_id={seed.ServiceId};
            """);
            if (hotel)
            {
                var listing = new StayListing(poi);
                listing.Update("UAT", true, true);
                db.Set<StayListing>().Add(listing);
                await db.SaveChangesAsync();
            }

            foreach (var u in await db.Users.Where(x => x.Id == staff || x.Id == staff2 || x.Id == seed.ActorId || x.Id == seed.TravelerId || x.Id == seed.OtherProviderId).ToListAsync())
            {
                if (u.Id != staff && u.Id != staff2) u.Email = category.ToLowerInvariant() + "-" + u.Email;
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

            seeds[seed.ServiceId] = seed;
            fixtures.Add(new { category, service = seed.ServiceId, poi, day = start.ToString("yyyy-MM-dd"), traveler = seed.TravelerId });
        }
        string PathFor(string name) => Path.Combine(folder, name);
        await File.WriteAllTextAsync(PathFor("fixture.json"), System.Text.Json.JsonSerializer.Serialize(fixtures));
        var originals = new Dictionary<long, (decimal? Deposit, string? Attributes)>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromHours(4));
        while (!File.Exists(PathFor("done")))
        {
            await Task.Delay(250, timeout.Token);
            if (!File.Exists(PathFor("request"))) continue;
            var parts = (await File.ReadAllTextAsync(PathFor("request"))).Split(',');
            File.Delete(PathFor("request"));
            var id = long.Parse(parts[1], CultureInfo.InvariantCulture);
            var arg = parts[2];
            var reply = "";
            try
            {
                switch (parts[0])
                {
                    // The booking starts now, keeping its length. A real booking starts at a published slot, so one is published.
                    case "arrival":
                        await database.ExecuteNonQueryAsync($"""
                        UPDATE commercial.ServiceBookings SET end_datetime=DATEADD(minute,-5+ISNULL(DATEDIFF(minute,start_datetime,end_datetime),120),SYSUTCDATETIME()),
                          start_datetime=DATEADD(minute,-5,SYSUTCDATETIME()) WHERE service_booking_id={id};
                        INSERT INTO commercial.ServiceAvailability(service_id,starts_at,quantity)
                          SELECT b.service_id, b.start_datetime, CASE WHEN s.service_category='Restaurant' THEN 20 ELSE 2 END
                          FROM commercial.ServiceBookings b JOIN commercial.Services s ON s.service_id=b.service_id
                          WHERE b.service_booking_id={id} AND s.service_category<>'Hotel'
                            AND NOT EXISTS(SELECT 1 FROM commercial.ServiceAvailability a WHERE a.service_id=b.service_id AND a.starts_at=b.start_datetime);
                        """);
                        break;
                    // A restaurant party 20 minutes late: past the 15-minute hold, the table still reserved.
                    case "late":
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET start_datetime=DATEADD(minute,-20,SYSUTCDATETIME()),end_datetime=DATEADD(minute,100,SYSUTCDATETIME()) WHERE service_booking_id={id}");
                        break;
                    // Starts in N minutes (arg), same length as before: early seating / early check-in.
                    case "soon":
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET end_datetime=DATEADD(minute,{int.Parse(arg, CultureInfo.InvariantCulture)}+DATEDIFF(minute,start_datetime,end_datetime),SYSUTCDATETIME()), start_datetime=DATEADD(minute,{int.Parse(arg, CultureInfo.InvariantCulture)},SYSUTCDATETIME()) WHERE service_booking_id={id}");
                        break;
                    // Ended N hours ago (arg): the overdue reminder path.
                    case "ended":
                        {
                            var hours = int.Parse(arg, CultureInfo.InvariantCulture);
                            await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET start_datetime=DATEADD(hour,{-hours - 2},SYSUTCDATETIME()), end_datetime=DATEADD(hour,{-hours},SYSUTCDATETIME()) WHERE service_booking_id={id}");
                            break;
                        }
                    // A stay whose check-in date is two days ago and that has not ended: the no-show path.
                    case "missed":
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET start_datetime=DATEADD(day,-2,SYSUTCDATETIME()), end_datetime=DATEADD(day,1,SYSUTCDATETIME()) WHERE service_booking_id={id}");
                        break;
                    // The reminder was sent long ago, so the next lifecycle pass escalates to Staff.
                    case "stale":
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET fulfilment_json=JSON_MODIFY(fulfilment_json,'$.Reminded','2020-01-01T00:00:00+00:00') WHERE service_booking_id={id}");
                        break;
                    // A finished scenario's day leaves the traveler calendar (it lists 14 dates); its bookings stay.
                    case "closeday":
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceAvailability SET quantity=0 WHERE service_id={id} AND CAST(DATEADD(hour,7,starts_at) AS date)='{arg}'");
                        break;
                    // The open payOS link of the booking expires, so the next payment opens a new one.
                    case "linkexpire":
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServicePaymentAttempts SET expires_at=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE service_booking_id={id} AND status='Pending'");
                        break;
                    case "paydeadline":
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET payment_deadline=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE service_booking_id={id}");
                        break;
                    case "offerage":
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceOffers SET expires_at=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE stay_inquiry_id={id} AND status='Open'");
                        break;
                    case "rooms":
                        await database.ExecuteNonQueryAsync($"UPDATE commercial.Services SET capacity={int.Parse(arg, CultureInfo.InvariantCulture)} WHERE service_id={id}");
                        break;
                    // A manual itinerary of traveler {id}; replies with its id (R30/H27 link a booking to it).
                    case "itinerary":
                        {
                            await using var context = database.CreateDbContext();
                            var itinerary = Itinerary.CreateManual(id, null, Itinerary.ActiveStatus, DateTimeOffset.UtcNow);
                            context.Itineraries.Add(itinerary);
                            await context.SaveChangesAsync();
                            reply = itinerary.Id.ToString(CultureInfo.InvariantCulture);
                            break;
                        }
                    // A gateway callback through the real completion path: dup (charged again, new bank reference),
                    // replay (same reference), late (paid now), intime (paid a minute before the deadline).
                    case "callback":
                        {
                            await using var context = database.CreateDbContext();
                            // "first…" targets the oldest link of the booking (a link opened earlier in another tab).
                            var attempts = context.ServicePaymentAttempts.AsNoTracking().Where(item => item.ServiceBookingId == id);
                            var attempt = arg.StartsWith("first", StringComparison.Ordinal)
                                ? await attempts.OrderBy(item => item.CreatedAtUtc).FirstAsync()
                                : await attempts.OrderByDescending(item => item.CreatedAtUtc).FirstAsync();
                            var booking = await context.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == id);
                            var paidAt = arg == "intime" && booking.PaymentDeadlineUtc is DateTimeOffset deadline ? deadline.AddMinutes(-1) : DateTimeOffset.UtcNow;
                            var reference = arg.EndsWith("replay", StringComparison.Ordinal) && attempt.GatewayReference != null
                                ? attempt.GatewayReference : "UAT-" + Guid.NewGuid().ToString("N")[..10];
                            using var scope = api.Services.CreateScope();
                            var completion = scope.ServiceProvider.GetRequiredService<TripMate.Application.Features.CommercialServices.Payments.ServicePaymentCompletion>();
                            var result = await completion.CompleteAsync(new TripMate.Application.Features.CommercialServices.Payments.VerifiedServicePayment(
                                attempt.OrderCode, attempt.AmountVnd, attempt.PaymentLinkId!, reference, paidAt), timeout.Token);
                            reply = result.Status + ":" + result.Outcome;
                            break;
                        }
                    case "lifecycle":
                        using (var scope = api.Services.CreateScope())
                            reply = (await scope.ServiceProvider.GetRequiredService<ServiceRequestLifecycleProcessor>().ProcessAsync(timeout.Token)).ToString(CultureInfo.InvariantCulture);
                        break;
                    // Another room type at the same hotel (upgrade / downgrade target); replies with its id.
                    case "addroom":
                        {
                            await using var context = database.CreateDbContext();
                            var source = await context.CommercialServices.Include(s => s.Provider).SingleAsync(s => s.Id == id);
                            var room = CommercialService.Create(source.Provider, source.ServiceCategory, "Phòng hướng biển UAT",
                                decimal.Parse(arg, CultureInfo.InvariantCulture), source.PriceUnit, CommercialService.AvailabilityAvailable,
                                "VND", true, null, null, null, DateTimeOffset.UtcNow, poiId: source.PoiId, capacity: 5);
                            context.CommercialServices.Add(room);
                            await context.SaveChangesAsync();
                            reply = room.Id.ToString(CultureInfo.InvariantCulture);
                            break;
                        }
                    // A competing confirmed booking by another traveler: "hold,serviceId,startIso|endIso|quantity".
                    case "hold":
                        {
                            var values = arg.Split('|');
                            var seed = seeds[id];
                            var other = seeds.Values.First(item => item.TravelerId != seed.TravelerId).TravelerId;
                            await using var context = database.CreateDbContext();
                            var holder = ServiceBooking.CreatePendingRequest(other, id, DateTimeOffset.Parse(values[0], CultureInfo.InvariantCulture),
                                DateTimeOffset.Parse(values[1], CultureInfo.InvariantCulture), int.Parse(values[2], CultureInfo.InvariantCulture),
                                200_000, DateTimeOffset.UtcNow);
                            holder.SetSubmission(Guid.NewGuid(), new string('b', 64), "Khách khác", "0905000999", "other@example.test");
                            holder.TryDecide(ServiceBooking.Confirmed, null, seed.ActorId, DateTimeOffset.UtcNow).Should().BeTrue();
                            context.ServiceBookings.Add(holder);
                            await context.SaveChangesAsync();
                            reply = holder.Id.ToString(CultureInfo.InvariantCulture);
                            break;
                        }
                    case "terms":
                        {
                            await using var context = database.CreateDbContext();
                            var service = await context.CommercialServices.SingleAsync(s => s.Id == id);
                            var entry = context.Entry(service);
                            if (arg == "enable")
                            {
                                originals.Add(id, (service.RefundableDepositAmount, service.AttributesJson));
                                var hotel = service.ServiceCategory == CommercialService.CategoryHotel;
                                entry.Property(s => s.RefundableDepositAmount).CurrentValue = hotel ? 300000 : 500000;
                                entry.Property(s => s.AttributesJson).CurrentValue = hotel
                                    ? """{"hotelSecurityEnabled":true,"lateFeePerHour":50000,"lateGraceMinutes":15,"lateFeeCap":150000}"""
                                    : """{"lateFeePerHour":50000,"lateGraceMinutes":15,"lateFeeCap":150000}""";
                                reply = "enabled";
                            }
                            else
                            {
                                var original = originals[id];
                                entry.Property(s => s.RefundableDepositAmount).CurrentValue = original.Deposit;
                                entry.Property(s => s.AttributesJson).CurrentValue = original.Attributes;
                                originals.Remove(id);
                                reply = "restored";
                            }
                            await context.SaveChangesAsync();
                            break;
                        }
                    case "minuteslate":
                        {
                            var minutes = int.Parse(arg, CultureInfo.InvariantCulture);
                            await database.ExecuteNonQueryAsync($"UPDATE commercial.ServiceBookings SET start_datetime=DATEADD(day,-2,SYSUTCDATETIME()), end_datetime=DATEADD(minute,{-minutes},SYSUTCDATETIME()) WHERE service_booking_id={id}");
                            reply = "shifted";
                            break;
                        }
                    case "check":
                        {
                            await using var context = database.CreateDbContext();
                            var b = await context.ServiceBookings.SingleAsync(x => x.Id == id);
                            await File.WriteAllTextAsync(PathFor("result"), System.Text.Json.JsonSerializer.Serialize(new
                            {
                                b.Status,
                                b.TotalPrice,
                                b.ActualAmount,
                                b.CommissionAmount,
                                b.RefundStatus,
                                b.RefundAmount,
                                b.RefundSettled,
                                b.NeedsReview,
                                b.AmountPaid,
                                b.PaymentPolicy,
                                b.Quantity,
                                b.StartAtUtc,
                                b.EndAtUtc,
                                b.ServiceId,
                                b.CancelledBy,
                                Use = b.ReadUse(),
                            }));
                            break;
                        }
                    default:
                        {
                            var policy = parts[0];
                            policy.Should().BeOneOf("Full", "Deposit", "PayAtVenue");
                            var day = DateOnly.ParseExact(arg, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                            await database.ExecuteNonQueryAsync($"""
                            UPDATE commercial.Services SET payment_policy='{policy}', deposit_percent={(policy == "Deposit" ? "30" : "NULL")} WHERE service_id={id};
                            DECLARE @qty int = CASE WHEN EXISTS(SELECT 1 FROM commercial.Services WHERE service_id={id} AND service_category='Restaurant') THEN 20 ELSE 2 END;
                            IF NOT EXISTS(SELECT 1 FROM commercial.ServiceAvailability WHERE service_id={id} AND starts_at='{day:yyyy-MM-dd}T05:00:00')
                              INSERT INTO commercial.ServiceAvailability(service_id,starts_at,quantity) VALUES ({id},'{day:yyyy-MM-dd}T05:00:00',@qty);
                            ELSE UPDATE commercial.ServiceAvailability SET quantity=@qty WHERE service_id={id} AND starts_at='{day:yyyy-MM-dd}T05:00:00' AND quantity=0;
                            """);
                            break;
                        }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // A bad test command must not take the host (and every later scenario) down.
                reply = "ERROR: " + error.Message;
            }
            await File.WriteAllTextAsync(PathFor("reply"), reply);
            await File.WriteAllTextAsync(PathFor("ack"), parts[3]);
        }
    }

    private static async Task<long> AddStaffAsync(SqlServerTestDatabase database, string email)
    {
        await using var db = database.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var staff = new User
        {
            Role = UserRole.Staff,
            Status = AccountStatus.Active,
            FullName = "Staff",
            Email = email,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        db.Users.Add(staff);
        await db.SaveChangesAsync();
        return staff.Id;
    }
}