using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.DirectPayment;

/// <summary>
/// TM-253 (specs/TM-253-change-terms-and-extension-units-spec.md) on SQL Server: a change is proposed and accepted over
/// HTTP, then the booking is read back with new requests. Amounts are checked, not only status codes.
/// </summary>
public sealed class ServiceChangeTermsSqlServerTests
{
    private sealed record Parties(long ProviderUserId, long TravelerId, long ProviderId, long? PoiId);

    private static async Task<Parties> SeedPartiesAsync(TripMate.Infrastructure.Persistence.ApplicationDbContext db, string category,
        DateTimeOffset now)
    {
        var providerUser = new User
        {
            Role = UserRole.ServiceProvider,
            Status = AccountStatus.Active,
            FullName = "Đối tác",
            Email = $"partner-{category}@example.test",
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        var traveler = new User
        {
            Role = UserRole.Traveler,
            Status = AccountStatus.Active,
            FullName = "Khách",
            Email = $"guest-{category}@example.test",
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        db.Users.AddRange(providerUser, traveler);
        await db.SaveChangesAsync();
        var provider = ServiceProvider.Create("Biển Xanh", category, ServiceProvider.StatusActive, "partner@example.test", "0905111222");
        provider.AssignAccount(providerUser);
        db.ServiceProviders.Add(provider);
        long? poiId = null;
        if (category == CommercialService.CategoryHotel)
        {
            var poiCategory = await db.PoiCategories.FirstOrDefaultAsync(value => value.Name == "Hotel") ?? PoiCategory.Create("Hotel", null);
            var poi = PointOfInterest.Create(poiCategory, "Biển Xanh Resort", 16.05m, 108.24m, providerUser.Id, now,
                address: "12 Võ Nguyên Giáp, Sơn Trà");
            db.PointsOfInterest.Add(poi);
            await db.SaveChangesAsync();
            db.ProviderPoiLinks.Add(ProviderPoiLink.Create(provider, poi));
            poiId = poi.Id;
        }
        await db.SaveChangesAsync();
        return new(providerUser.Id, traveler.Id, provider.Id, poiId);
    }

    private static ServiceBooking Confirmed(Parties p, CommercialService service, DateTimeOffset start, DateTimeOffset end,
        decimal total, DateTimeOffset sentAt, ServicePlace? place = null)
    {
        var booking = ServiceBooking.CreatePendingRequest(p.TravelerId, service.Id, start, end, 1, total, sentAt,
            serviceOption: service.Name);
        booking.SetSubmission(Guid.NewGuid(), new string('e', 64), "Khách", "0905000999", "guest@example.test");
        booking.PlanUse(service, terms: ServiceTerms.Capture(service, booking.PaymentPolicy, place, sentAt));
        booking.TryAccept(p.ProviderUserId, sentAt.AddMinutes(20)).Should().BeTrue();
        return booking;
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(HttpClient client, string url, object body)
    {
        using var response = await client.PostAsJsonAsync(url, body);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Extension_after_a_unit_switch_is_billed_by_the_agreed_day_and_read_back_with_new_requests()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var pickup = now.AddHours(-1);
        long bookingId;
        await using (var db = database.CreateDbContext())
        {
            var p = await SeedPartiesAsync(db, CommercialService.CategoryVehicle, now);
            var partner = await db.ServiceProviders.SingleAsync(item => item.Id == p.ProviderId);
            var wave = CommercialService.Create(partner, CommercialService.CategoryVehicle, "Xe số Wave", 200_000m,
                CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true, 1_000_000m, null,
                """{"lateFeePerHour":50000}""", now.AddDays(-10), fulfilmentLocationLabel: "Bãi xe A");
            db.CommercialServices.Add(wave);
            await db.SaveChangesAsync();
            db.ServiceAvailability.AddRange(new ServiceAvailability(wave.Id, pickup, 1), new ServiceAvailability(wave.Id, pickup.AddDays(1), 1));
            var booking = Confirmed(p, wave, pickup, pickup.AddHours(24), 200_000m, pickup.AddHours(-5));
            var use = booking.ReadUse()!;
            booking.ApplyUse("provider", p.ProviderUserId, pickup, "start", "Biên bản giao xe", use.Balance + use.Security).Should().BeTrue();
            booking.ApplyUse("traveler", p.TravelerId, pickup, "receive", null, 0).Should().BeTrue();
            db.ServiceBookings.Add(booking);
            await db.SaveChangesAsync();
            bookingId = booking.Id;
            // The provider switches the listing to a flat price per rental while the vehicle is out.
            wave.Update(wave.Name, wave.PriceAmount, CommercialService.PriceUnitPerItem, wave.AvailabilityStatus, true,
                wave.RefundableDepositAmount, null, wave.AttributesJson, now, fulfilmentLocationLabel: wave.FulfilmentLocationLabel);
            await db.SaveChangesAsync();
        }

        long travelerId, providerUserId;
        await using (var db = database.CreateDbContext())
        {
            var stored = await db.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == bookingId);
            travelerId = stored.TravelerUserId;
            providerUserId = stored.RespondedByUserId!.Value;
        }
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var traveler = api.CreateAuthenticatedClient(travelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(providerUserId, UserRole.ServiceProvider);

        var view = await ReadAsync(traveler, $"/api/v1/traveler/service-ops/{bookingId}/changes");
        var proposed = await PostAsync(traveler, $"/api/v1/traveler/service-ops/{bookingId}/changes",
            new ChangeProposal(view.GetProperty("version").GetString()!, pickup, pickup.AddHours(48), 1, Note: "Gia hạn 1 ngày"));
        proposed.Status.Should().Be(HttpStatusCode.OK, proposed.Body.ToString());
        proposed.Body.GetProperty("changes")[0].GetProperty("change").GetProperty("amount").GetDecimal().Should().Be(400_000m);

        // Two accepts with the same version (a double tap or a retried request): exactly one applies.
        var version = proposed.Body.GetProperty("version").GetString()!;
        var accepts = await Task.WhenAll(
            PostAsync(provider, $"/api/v1/provider/service-ops/{bookingId}/changes/1", new ChangeDecision(version, "accept")),
            PostAsync(provider, $"/api/v1/provider/service-ops/{bookingId}/changes/1", new ChangeDecision(version, "accept")));
        accepts.Select(item => item.Status).Should().BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });

        var slip = await ReadAsync(traveler, $"/api/v1/traveler/service-booking-requests/{bookingId}");
        slip.GetProperty("estimatedAmount").GetDecimal().Should().Be(400_000m);
        slip.GetProperty("priceUnit").GetString().Should().Be(CommercialService.PriceUnitPerDay);
        var changes = await ReadAsync(provider, $"/api/v1/provider/service-ops/{bookingId}/changes");
        changes.GetProperty("totalPrice").GetDecimal().Should().Be(400_000m);
        var change = changes.GetProperty("changes")[0].GetProperty("change");
        change.GetProperty("status").GetString().Should().Be(ServiceBooking.ChangeAccepted);
        change.GetProperty("due").GetDecimal().Should().Be(200_000m);
        await using (var verify = database.CreateDbContext())
        {
            var stored = await verify.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == bookingId);
            stored.ReadUse()!.Added.Should().Be(200_000m, "the extra day is added once and collected at the end");
            stored.RefundAmount.Should().Be(0m);
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Room_change_freezes_the_terms_proposed_and_new_requests_read_them_back()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var checkIn = ServiceBooking.VietnamDateAt(now.AddDays(5), ServiceBooking.HotelCheckInTime);
        var checkOut = ServiceBooking.VietnamDateAt(now.AddDays(7), ServiceBooking.HotelCheckOutTime);
        long bookingId, roomA, roomB, travelerId, providerUserId;
        await using (var db = database.CreateDbContext())
        {
            var p = await SeedPartiesAsync(db, CommercialService.CategoryHotel, now);
            var partner = await db.ServiceProviders.SingleAsync(item => item.Id == p.ProviderId);
            var a = CommercialService.Create(partner, CommercialService.CategoryHotel, "Phòng A Standard", 1_000_000m,
                CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null,
                now.AddDays(-10), poiId: p.PoiId, capacity: 3, fulfilmentLocationLabel: "Tòa A",
                pickupOrArrivalInstructions: "Nhận phòng ở quầy tòa A.", cancellationPolicySummary: "Lưu ý A.");
            var b = CommercialService.Create(partner, CommercialService.CategoryHotel, "Phòng B Deluxe", 1_500_000m,
                CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, 500_000m, null,
                """{"hotelSecurityEnabled":true,"lateFeePerHour":100000}""", now.AddDays(-10), poiId: p.PoiId, capacity: 2,
                fulfilmentLocationLabel: "Tòa B", pickupOrArrivalInstructions: "Nhận phòng ở sảnh tòa B, mang CCCD.",
                cancellationPolicySummary: "Lưu ý B: hồ bơi đóng lúc 22:00.");
            db.CommercialServices.AddRange(a, b);
            await db.SaveChangesAsync();
            var booking = Confirmed(p, a, checkIn, checkOut, 2_000_000m, now.AddHours(-3),
                new ServicePlace("12 Võ Nguyên Giáp, Sơn Trà", 16.05m, 108.24m));
            db.ServiceBookings.Add(booking);
            await db.SaveChangesAsync();
            (bookingId, roomA, roomB, travelerId, providerUserId) = (booking.Id, a.Id, b.Id, p.TravelerId, p.ProviderUserId);
        }

        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var traveler = api.CreateAuthenticatedClient(travelerId, UserRole.Traveler);
        using var provider = api.CreateAuthenticatedClient(providerUserId, UserRole.ServiceProvider);
        var view = await ReadAsync(traveler, $"/api/v1/traveler/service-ops/{bookingId}/changes");
        var option = view.GetProperty("options").EnumerateArray().Single(item => item.GetProperty("id").GetInt64() == roomB);
        var staleVersion = view.GetProperty("version").GetString()!;
        var proposed = await PostAsync(traveler, $"/api/v1/traveler/service-ops/{bookingId}/changes",
            new ChangeProposal(staleVersion, checkIn, checkOut, 1, roomB, Note: "Đổi sang phòng B",
                ExpectedTerms: option.GetProperty("terms").GetProperty("code").GetString(),
                ExpectedPriceAmount: option.GetProperty("priceAmount").GetDecimal(),
                ExpectedPriceUnit: option.GetProperty("priceUnit").GetString()));
        proposed.Status.Should().Be(HttpStatusCode.OK, proposed.Body.ToString());
        var pendingChange = proposed.Body.GetProperty("changes")[0].GetProperty("change");
        pendingChange.GetProperty("amount").GetDecimal().Should().Be(3_000_000m);
        pendingChange.GetProperty("targetTerms").GetProperty("serviceName").GetString().Should().Be("Phòng B Deluxe");
        (await ReadAsync(traveler, $"/api/v1/traveler/service-booking-requests/{bookingId}"))
            .GetProperty("serviceName").GetString().Should().Be("Phòng A Standard", "nothing changes while the proposal is pending");

        // The provider edits room B while the proposal is pending; the traveler agreed to the room as proposed.
        await using (var db = database.CreateDbContext())
        {
            var b = await db.CommercialServices.SingleAsync(item => item.Id == roomB);
            b.Update("Phòng B Deluxe (sửa)", 1_900_000m, CommercialService.PriceUnitPerNight, b.AvailabilityStatus, true, 900_000m,
                null, b.AttributesJson, now, poiId: b.PoiId, capacity: b.Capacity, fulfilmentLocationLabel: "Tòa C",
                pickupOrArrivalInstructions: "Đã đổi chỗ nhận phòng.", cancellationPolicySummary: "Lưu ý mới.");
            await db.SaveChangesAsync();
        }

        var stale = await PostAsync(provider, $"/api/v1/provider/service-ops/{bookingId}/changes/1", new ChangeDecision(staleVersion, "accept"));
        stale.Status.Should().Be(HttpStatusCode.Conflict, "the proposal changed the booking's row version");
        var accepted = await PostAsync(provider, $"/api/v1/provider/service-ops/{bookingId}/changes/1",
            new ChangeDecision(proposed.Body.GetProperty("version").GetString()!, "accept"));
        accepted.Status.Should().Be(HttpStatusCode.OK, accepted.Body.ToString());

        var slip = await ReadAsync(traveler, $"/api/v1/traveler/service-booking-requests/{bookingId}");
        slip.GetProperty("serviceName").GetString().Should().Be("Phòng B Deluxe");
        slip.GetProperty("estimatedAmount").GetDecimal().Should().Be(3_000_000m);
        slip.GetProperty("priceUnit").GetString().Should().Be(CommercialService.PriceUnitPerNight);
        slip.GetProperty("fulfilmentLocationLabel").GetString().Should().Be("Tòa B");
        slip.GetProperty("pickupOrArrivalInstructions").GetString().Should().Be("Nhận phòng ở sảnh tòa B, mang CCCD.");
        slip.GetProperty("cancellationPolicySummary").GetString().Should().Be("Lưu ý B: hồ bơi đóng lúc 22:00.");
        slip.GetProperty("refundableDepositAmount").GetDecimal().Should().Be(500_000m);
        slip.GetProperty("staySecurity").GetDecimal().Should().Be(500_000m);
        slip.GetProperty("locationAddress").GetString().Should().Be("12 Võ Nguyên Giáp, Sơn Trà");
        slip.GetProperty("termsSavedAtUtc").ValueKind.Should().Be(JsonValueKind.String);
        slip.GetProperty("providerContactPhone").GetString().Should().Be("0905111222");
        var detail = await ReadAsync(provider, $"/api/v1/provider/service-booking-requests/{bookingId}");
        detail.GetProperty("serviceId").GetInt64().Should().Be(roomB);
        detail.GetProperty("estimatedAmount").GetDecimal().Should().Be(3_000_000m);
        await using (var verify = database.CreateDbContext())
        {
            var stored = await verify.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == bookingId);
            stored.ServiceId.Should().Be(roomB);
            var history = stored.ReadUse()!.Changes!.Single();
            (history.OldServiceId, history.ServiceId, history.Status).Should().Be((roomA, roomB, ServiceBooking.ChangeAccepted));
            stored.ReadUse()!.Terms!.ServiceId.Should().Be(roomB);
        }
    }
}