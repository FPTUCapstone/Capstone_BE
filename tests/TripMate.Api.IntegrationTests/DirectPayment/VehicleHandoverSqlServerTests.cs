using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Api.IntegrationTests.Infrastructure;
using TripMate.Api.IntegrationTests.ServiceProviderRequests;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.IntegrationTests.DirectPayment;

public sealed class VehicleHandoverSqlServerTests
{
    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Two_pickups_with_one_late_return_share_one_spare_vehicle_until_return()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryVehicle);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        await using var db = database.CreateDbContext();
        var service = await db.CommercialServices.SingleAsync(s => s.Id == seed.ServiceId);
        var pickup = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddMinutes(-15);
        var previous = pickup.AddHours(-3);
        db.ServiceAvailability.AddRange(new ServiceAvailability(seed.ServiceId, previous, 2),
            new ServiceAvailability(seed.ServiceId, pickup, 2));
        ServiceBooking Hold(DateTimeOffset start, DateTimeOffset end)
        {
            var booking = ServiceBooking.CreatePendingRequest(seed.TravelerId, seed.ServiceId, start, end, 1,
                200_000, previous.AddHours(-2));
            booking.SetSubmission(Guid.NewGuid(), new string('b', 64), "Khách", "0905000999", "customer@example.test");
            booking.PlanUse(service);
            booking.TryDecide(ServiceBooking.Confirmed, null, seed.ActorId, previous.AddHours(-1)).Should().BeTrue();
            db.ServiceBookings.Add(booking);
            return booking;
        }

        var late = Hold(previous, pickup);
        var first = Hold(pickup, pickup.AddHours(3));
        var second = Hold(pickup, pickup.AddHours(3));
        var use = late.ReadUse()!;
        var amount = use.Security + use.Balance;
        late.ApplyUse("provider", seed.ActorId, previous, "start", "Bàn giao lần đầu", amount).Should().BeTrue();
        late.ApplyUse("traveler", seed.TravelerId, previous, "receive", null, 0).Should().BeTrue();
        await db.SaveChangesAsync();

        async Task<HttpStatusCode> Act(ServiceBooking booking, string action, decimal paid)
        {
            var body = new UseChange(Convert.ToBase64String(booking.RowVersion), action, "Biên bản xe", paid);
            using var response = await provider.PostAsJsonAsync($"/api/v1/provider/service-ops/{booking.Id}", body);
            return response.StatusCode;
        }

        var results = await Task.WhenAll(Act(first, "start", amount), Act(second, "start", amount));
        results.Should().BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        var waiting = results[0] == HttpStatusCode.Conflict ? first : second;
        (await Act(late, "finish", 0)).Should().Be(HttpStatusCode.OK);
        (await Act(waiting, "start", amount)).Should().Be(HttpStatusCode.OK);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Vehicle_extension_and_competing_booking_accept_share_the_last_vehicle_without_double_booking()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryVehicle);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        await using var db = database.CreateDbContext();
        var service = await db.CommercialServices.SingleAsync(s => s.Id == seed.ServiceId);
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var pickup = now.AddMinutes(-15);
        var end1 = pickup.AddHours(3);
        var end2 = pickup.AddHours(6);
        db.ServiceAvailability.AddRange(new ServiceAvailability(seed.ServiceId, pickup, 1),
            new ServiceAvailability(seed.ServiceId, end1, 1));

        var active = ServiceBooking.CreatePendingRequest(seed.TravelerId, seed.ServiceId, pickup, end1, 1,
            200_000, pickup.AddHours(-2));
        active.SetSubmission(Guid.NewGuid(), new string('c', 64), "Khách A", "0905000111", "a@example.test");
        active.PlanUse(service);
        active.TryDecide(ServiceBooking.Confirmed, null, seed.ActorId, pickup.AddHours(-1)).Should().BeTrue();
        var use = active.ReadUse()!;
        active.ApplyUse("provider", seed.ActorId, pickup, "start", "Bàn giao xe A", use.Security + use.Balance).Should().BeTrue();
        active.ApplyUse("traveler", seed.TravelerId, pickup, "receive", null, 0).Should().BeTrue();
        active.ProposeChange("traveler", now, pickup, end2, 1, service.Id, service.Name, 400_000, "Gia hạn thêm 3 giờ").Should().BeNull();

        var competing = ServiceBooking.CreatePendingRequest(seed.TravelerId, seed.ServiceId, end1, end2, 1,
            200_000, now.AddMinutes(-10));
        competing.SetSubmission(Guid.NewGuid(), new string('d', 64), "Khách B", "0905000222", "b@example.test");
        competing.PlanUse(service);
        db.ServiceBookings.AddRange(active, competing);
        await db.SaveChangesAsync();

        async Task<HttpStatusCode> AcceptExtension()
        {
            using var response = await provider.PostAsJsonAsync(
                $"/api/v1/provider/service-ops/{active.Id}/changes/1",
                new ChangeDecision(Convert.ToBase64String(active.RowVersion), "accept"));
            return response.StatusCode;
        }

        async Task<HttpStatusCode> AcceptCompeting()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"/api/v1/provider/service-booking-requests/{competing.Id}/decision");
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            request.Content = JsonContent.Create(new
            {
                decision = ServiceBooking.Confirmed,
                reason = (string?)null,
                rowVersion = Convert.ToBase64String(competing.RowVersion),
            });
            using var response = await provider.SendAsync(request);
            return response.StatusCode;
        }

        var results = await Task.WhenAll(AcceptExtension(), AcceptCompeting());
        results.Should().BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });

        await using var verify = database.CreateDbContext();
        var storedActive = await verify.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == active.Id);
        var storedCompeting = await verify.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == competing.Id);
        (storedActive.EndAtUtc == end2 && storedCompeting.Status == ServiceBooking.Confirmed).Should().BeFalse();
        (storedActive.EndAtUtc == end2 || storedCompeting.Status == ServiceBooking.Confirmed).Should().BeTrue();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Early_seating_and_traveler_cancellation_race_keeps_booking_state_consistent()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var seed = await ServiceProviderRequestSqlServerTests.SeedAsync(database, includeBooking: false,
            categoryName: CommercialService.CategoryRestaurant);
        await using var api = new TripMateApiFactory(sqlServerConnectionString: database.ConnectionString);
        using var provider = api.CreateAuthenticatedClient(seed.ActorId, UserRole.ServiceProvider);
        using var traveler = api.CreateAuthenticatedClient(seed.TravelerId, UserRole.Traveler);
        await using var db = database.CreateDbContext();
        var service = await db.CommercialServices.SingleAsync(s => s.Id == seed.ServiceId);
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var start = now.AddMinutes(30);
        var end = start.AddHours(2);
        db.ServiceAvailability.AddRange(new ServiceAvailability(seed.ServiceId, now.AddHours(-1), 6),
            new ServiceAvailability(seed.ServiceId, start, 6));

        var booking = ServiceBooking.CreatePendingRequest(seed.TravelerId, seed.ServiceId, start, end, 2,
            400_000, now.AddHours(-2));
        booking.SetSubmission(Guid.NewGuid(), new string('e', 64), "Khách", "0905000333", "r@example.test");
        booking.PlanUse(service);
        booking.TryDecide(ServiceBooking.Confirmed, null, seed.ActorId, now.AddHours(-1)).Should().BeTrue();
        db.ServiceBookings.Add(booking);
        await db.SaveChangesAsync();

        async Task<HttpStatusCode> SeatEarly()
        {
            var body = new UseChange(Convert.ToBase64String(booking.RowVersion), "seat", "Xếp bàn 2 khách sớm", 0);
            using var response = await provider.PostAsJsonAsync($"/api/v1/provider/service-ops/{booking.Id}", body);
            return response.StatusCode;
        }

        async Task<HttpStatusCode> CancelBooking()
        {
            using var response = await traveler.PostAsync($"/api/v1/traveler/service-booking-requests/{booking.Id}/cancel", null);
            return response.StatusCode;
        }

        var results = await Task.WhenAll(SeatEarly(), CancelBooking());
        results.Count(code => code == HttpStatusCode.OK).Should().Be(1);

        await using var verify = database.CreateDbContext();
        var stored = await verify.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id);
        if (results[0] == HttpStatusCode.OK)
        {
            results[1].Should().Be(HttpStatusCode.Conflict);
            stored.Status.Should().Be(ServiceBooking.Confirmed);
            stored.ReadUse()!.Stage.Should().Be("Seated");
        }
        else
        {
            stored.Status.Should().Be(ServiceBooking.Cancelled);
            stored.ReadUse()!.Stage.Should().Be("Ready");
        }
    }
}