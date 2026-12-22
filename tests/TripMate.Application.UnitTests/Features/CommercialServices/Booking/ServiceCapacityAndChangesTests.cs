using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Booking;

/// <summary>G11 (one capacity rule everywhere), H06/H07 (hotel rooms per night) and change requests through the handler.</summary>
public sealed class ServiceCapacityAndChangesTests
{
    // 17:00, 18:00, 19:00 Vietnam on 20/12/2026; "now" is a day earlier.
    private static readonly DateTimeOffset Five = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Six = Five.AddHours(1);
    private static readonly DateTimeOffset Seven = Five.AddHours(2);
    private static readonly DateTimeOffset Now = Five.AddDays(-1);

    private sealed record Fixture(TestDbContext Db, CommercialService Service, User Provider, User Traveler,
        IServiceProviderRequestLock Locks);

    private static async Task<Fixture> SeedAsync(string category, int? capacity = null, params (DateTimeOffset At, int Qty)[] slots)
    {
        var db = TestDbContext.Create();
        var providerUser = new User { FullName = "Owner", Email = "owner@example.test", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
        var traveler = new User { FullName = "Guest", Email = "guest@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active };
        db.Users.AddRange(providerUser, traveler);
        await db.SaveChangesAsync();
        var provider = ServiceProvider.Create("Owner", category, ServiceProvider.StatusActive);
        provider.AssignAccount(providerUser);
        db.ServiceProviders.Add(provider);
        var unit = category switch
        {
            CommercialService.CategoryHotel => CommercialService.PriceUnitPerNight,
            CommercialService.CategoryVehicle => CommercialService.PriceUnitPerItem,
            _ => CommercialService.PriceUnitPerPerson,
        };
        var service = CommercialService.Create(provider, category, "Dịch vụ", 200_000m, unit, CommercialService.AvailabilityAvailable,
            "VND", true, null, null, null, Now.AddDays(-10), capacity: capacity);
        db.CommercialServices.Add(service);
        await db.SaveChangesAsync();
        foreach (var (at, qty) in slots) db.ServiceAvailability.Add(new ServiceAvailability(service.Id, at, qty));
        await db.SaveChangesAsync();
        var locks = new Mock<IServiceProviderRequestLock>();
        locks.Setup(l => l.AcquireAvailabilityAsync(It.IsAny<long>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        locks.Setup(l => l.AcquireBookingAsync(It.IsAny<long>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        locks.Setup(l => l.AcquireOperationAsync(It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        return new(db, service, providerUser, traveler, locks.Object);
    }

    private static async Task<ServiceBooking> HoldAsync(Fixture f, DateTimeOffset start, DateTimeOffset? end, int quantity,
        decimal amount = 400_000)
    {
        var held = ServiceBooking.CreatePendingRequest(f.Traveler.Id, f.Service.Id, start, end, quantity, amount, Now.AddHours(-2));
        held.SetSubmission(Guid.NewGuid(), new string('a', 64), "Guest", "0905123456", "guest@example.test");
        held.PlanUse(f.Service);
        held.TryDecide(ServiceBooking.Confirmed, null, f.Provider.Id, Now.AddHours(-1)).Should().BeTrue();
        f.Db.ServiceBookings.Add(held);
        await f.Db.SaveChangesAsync();
        return held;
    }

    [Fact]
    public async Task A_slot_reduced_or_closed_inside_the_window_limits_an_earlier_long_booking()
    {
        var reduced = await SeedAsync(CommercialService.CategoryRestaurant, null, (Five, 6), (Six, 2), (Seven, 6));
        (await ServiceCapacity.CheckAsync(reduced.Db, reduced.Locks, reduced.Service, Five, Seven, 4, CancellationToken.None))
            .Should().Be(ServiceCapacityResult.Full, "18:00 only seats 2");
        (await ServiceCapacity.CheckAsync(reduced.Db, reduced.Locks, reduced.Service, Five, Six, 4, CancellationToken.None))
            .Should().Be(ServiceCapacityResult.Fits, "back-to-back with the reduced slot");

        var closed = await SeedAsync(CommercialService.CategoryRestaurant, null, (Five, 6), (Six, 0));
        (await ServiceCapacity.CheckAsync(closed.Db, closed.Locks, closed.Service, Five, Seven, 1, CancellationToken.None))
            .Should().Be(ServiceCapacityResult.Full, "the restaurant stops serving at 18:00");
    }

    [Fact]
    public async Task Calendar_shows_what_a_submit_would_accept()
    {
        var f = await SeedAsync(CommercialService.CategoryRestaurant, null, (Five, 6), (Six, 6), (Seven, 6));
        await HoldAsync(f, Six, Six.AddHours(2), 4);
        var handler = new CommercialServiceBookingHandler(f.Db,
            new FakeCurrentUserService { UserId = f.Traveler.Id, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Now }, f.Locks);
        var slots = (await handler.Handle(new ListCommercialServiceSlots(f.Service.Id, false, Now, Now.AddDays(2)),
            CancellationToken.None)).Value;
        slots.Single(slot => slot.StartsAt == Five).RemainingQuantity.Should().Be(2, "a 17:00 table for 2 hours overlaps 18:00–19:00");
        slots.Single(slot => slot.StartsAt == Six).RemainingQuantity.Should().Be(2);
        slots.Single(slot => slot.StartsAt == Seven).RemainingQuantity.Should().Be(2);
    }

    [Fact]
    public async Task Hotel_rooms_are_counted_night_by_night_and_the_check_out_day_is_free()
    {
        var checkIn = ServiceBooking.VietnamDateAt(new DateOnly(2026, 12, 20), ServiceBooking.HotelCheckInTime);
        var f = await SeedAsync(CommercialService.CategoryHotel, 3);
        await HoldAsync(f, checkIn.AddDays(1), ServiceBooking.VietnamDateAt(new DateOnly(2026, 12, 23), ServiceBooking.HotelCheckOutTime), 2);
        // Held: nights 21 and 22 with 2 rooms. Asking 20→23 for 2 rooms: night 21 would need 4 of 3.
        (await ServiceCapacity.CheckStayAsync(f.Db, f.Locks, f.Service, checkIn, ServiceBooking.VietnamDateAt(new DateOnly(2026, 12, 23),
            ServiceBooking.HotelCheckOutTime), 2, CancellationToken.None)).Should().Be(ServiceCapacityResult.Full);
        (await ServiceCapacity.CheckStayAsync(f.Db, f.Locks, f.Service, checkIn, ServiceBooking.VietnamDateAt(new DateOnly(2026, 12, 21),
            ServiceBooking.HotelCheckOutTime), 3, CancellationToken.None)).Should().Be(ServiceCapacityResult.Fits, "check-out on the 21st frees the room");
        (await ServiceCapacity.CheckStayAsync(f.Db, f.Locks, f.Service, checkIn, checkIn.AddDays(1), 4, CancellationToken.None))
            .Should().Be(ServiceCapacityResult.Full, "more rooms than the type has");
    }

    private static ServiceChangesHandler Changes(Fixture f, string role, DateTimeOffset now) => new(f.Db,
        new FakeCurrentUserService
        {
            UserId = role == "traveler" ? f.Traveler.Id : f.Provider.Id,
            Role = role == "traveler" ? nameof(UserRole.Traveler) : nameof(UserRole.ServiceProvider),
        },
        new FakeDateTimeProvider { UtcNow = now }, f.Locks);

    [Theory]
    [InlineData("traveler", null, null)]
    [InlineData("traveler", 250000, null)]
    [InlineData("traveler", null, "PerPerson")]
    [InlineData("traveler", 200000, "PerPerson")]
    [InlineData("traveler", 300000, "PerPerson")]
    [InlineData("traveler", 250000, "PerItem")]
    [InlineData("provider", 200000, "PerPerson")]
    public async Task Switching_service_requires_the_displayed_rate_and_unit_before_recording_a_proposal(
        string role, int? rate, string? unit)
    {
        var f = await SeedAsync(CommercialService.CategoryRestaurant, null, (Five, 6));
        var mine = await HoldAsync(f, Five, Seven, 2);
        var other = CommercialService.Create(f.Service.Provider, CommercialService.CategoryRestaurant, "Thực đơn mới",
            250_000m, CommercialService.PriceUnitPerPerson, CommercialService.AvailabilityAvailable,
            "VND", true, null, null, null, Now.AddDays(-1));
        f.Db.CommercialServices.Add(other);
        await f.Db.SaveChangesAsync();
        f.Db.ServiceAvailability.Add(new ServiceAvailability(other.Id, Five, 6));
        await f.Db.SaveChangesAsync();
        var handler = Changes(f, role, Now);
        var view = (await handler.Handle(new ServiceChanges(role, mine.Id), CancellationToken.None)).Value;
        var option = view.Options.Single(o => o.Id == other.Id);
        ChangeProposal Proposal(decimal? expectedPriceAmount, string? expectedPriceUnit) =>
            JsonSerializer.Deserialize<ChangeProposal>(JsonSerializer.Serialize(new
            {
                view.Version,
                startsAt = Five,
                endsAt = Seven,
                quantity = 2,
                serviceId = other.Id,
                note = "Đổi thực đơn",
                expectedTerms = option.Terms?.Code,
                expectedPriceAmount,
                expectedPriceUnit,
            }), JsonSerializerOptions.Web)!;

        var refused = await handler.Handle(new ServiceChanges(role, mine.Id, Proposal(rate, unit)), CancellationToken.None);
        refused.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
        var unchanged = (await handler.Handle(new ServiceChanges(role, mine.Id), CancellationToken.None)).Value;
        unchanged.Changes.Should().BeEmpty();
        unchanged.TotalPrice.Should().Be(400_000);
        unchanged.ServiceId.Should().Be(f.Service.Id);
        var retry = await handler.Handle(new ServiceChanges(role, mine.Id, Proposal(option.PriceAmount, option.PriceUnit)), CancellationToken.None);
        retry.IsSuccess.Should().BeTrue(retry.ErrorMessage);
        retry.Value.Changes.Single().Change.Amount.Should().Be(500_000);
    }

    [Fact]
    public async Task More_guests_than_the_window_can_seat_is_refused_and_the_booking_kept()
    {
        var f = await SeedAsync(CommercialService.CategoryRestaurant, null, (Five, 6), (Six, 6));
        var mine = await HoldAsync(f, Five, Seven, 2);
        await HoldAsync(f, Six, Six.AddHours(2), 3);
        var view = (await Changes(f, "traveler", Now).Handle(new ServiceChanges("traveler", mine.Id), CancellationToken.None)).Value;

        var tooMany = await Changes(f, "traveler", Now).Handle(new ServiceChanges("traveler", mine.Id,
            new ChangeProposal(view.Version, Five, Seven, 4, Note: "Thêm 2 khách")), CancellationToken.None);
        tooMany.ErrorCode.Should().Be(ServiceChangesHandler.NoCapacity);
        var ok = await Changes(f, "traveler", Now).Handle(new ServiceChanges("traveler", mine.Id,
            new ChangeProposal(view.Version, Five, Seven, 3, Note: "Thêm 1 khách")), CancellationToken.None);
        ok.IsSuccess.Should().BeTrue(ok.ErrorMessage);
        ok.Value.Changes.Single().Change.Amount.Should().Be(600_000, "the booking's own price per guest");
        (await f.Db.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == mine.Id)).Quantity.Should().Be(2);

        var accept = await Changes(f, "provider", Now.AddMinutes(5)).Handle(new ServiceChanges("provider", mine.Id, null, 1,
            new ChangeDecision(ok.Value.Version, "accept")), CancellationToken.None);
        accept.IsSuccess.Should().BeTrue(accept.ErrorMessage);
        var stored = await f.Db.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == mine.Id);
        stored.Quantity.Should().Be(3);
        stored.TotalPrice.Should().Be(600_000);
    }

    private static decimal ToCollect(ServiceBooking booking) => booking.ReadUse()!.Balance + booking.ReadUse()!.Security;

    [Theory]
    [InlineData(2, 0, true)]
    [InlineData(1, 0, false)]
    [InlineData(0, 0, true)] // the 10:00 slot is still open with 2 vehicles
    public async Task A_closed_slot_stops_new_bookings_but_not_the_handover_of_a_confirmed_one(int pickupQty, int nowQty,
        bool canStart)
    {
        // TM-253 service terms §3.5: the provider closed the current hour (Quantity 0) after both rentals were confirmed.
        var f = await SeedAsync(CommercialService.CategoryVehicle, null, (Five, 2), (Six, pickupQty), (Seven, nowQty));
        var first = await HoldAsync(f, Five, Seven.AddHours(1), 1);
        var next = await HoldAsync(f, Six, Seven.AddHours(2), 1);
        first.ApplyUse("provider", f.Provider.Id, Five, "start", "Biên bản giao xe", ToCollect(first)).Should().BeTrue();
        first.ApplyUse("traveler", f.Traveler.Id, Five, "receive", null, 0).Should().BeTrue();
        await f.Db.SaveChangesAsync();
        var handler = new ServiceOperationsHandler(f.Db,
            new FakeCurrentUserService { UserId = f.Provider.Id, Role = nameof(UserRole.ServiceProvider) },
            new FakeDateTimeProvider { UtcNow = Seven.AddMinutes(5) }, f.Locks);

        var result = await handler.Handle(new ServiceOperations("provider", next.Id,
            new UseChange(Convert.ToBase64String(next.RowVersion), "start", "Giao xe", ToCollect(next))), CancellationToken.None);

        result.IsSuccess.Should().Be(canStart, result.ErrorMessage);
    }

    [Theory]
    [InlineData(1, true, false, false)]
    [InlineData(1, false, false, false)]
    [InlineData(2, true, false, true)]
    [InlineData(1, true, true, true)]
    public async Task Vehicle_handover_counts_unreturned_units_even_after_planned_end(
        int available, bool received, bool returned, bool canStart)
    {
        var f = await SeedAsync(CommercialService.CategoryVehicle, null, (Five, available), (Six, available));
        var first = await HoldAsync(f, Five, Six, 1);
        var next = await HoldAsync(f, Six, Seven, 1);
        first.ApplyUse("provider", f.Provider.Id, Five, "start", "Biên bản giao xe", ToCollect(first)).Should().BeTrue();
        if (received)
            first.ApplyUse("traveler", f.Traveler.Id, Five, "receive", null, 0).Should().BeTrue();
        if (returned)
            first.ApplyUse("provider", f.Provider.Id, Six, "finish", "Xe đã về", 0).Should().BeTrue();
        await f.Db.SaveChangesAsync();
        var handler = new ServiceOperationsHandler(f.Db,
            new FakeCurrentUserService { UserId = f.Provider.Id, Role = nameof(UserRole.ServiceProvider) },
            new FakeDateTimeProvider { UtcNow = Six.AddMinutes(1) }, f.Locks);
        var result = await handler.Handle(new ServiceOperations("provider", next.Id,
            new UseChange(Convert.ToBase64String(next.RowVersion), "start", "Giao xe kế tiếp", ToCollect(next))), CancellationToken.None);
        result.IsSuccess.Should().Be(canStart);
        if (!canStart) result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
        var stored = await f.Db.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == next.Id);
        stored.ReadUse()!.Stage.Should().Be(canStart ? "Receipt" : "Ready");
        Mock.Get(f.Locks).Verify(l => l.AcquireAvailabilityAsync(f.Service.Id, ServiceCapacity.ServiceWideLockInstant,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Active_daily_rental_requires_a_published_slot_for_each_extra_day()
    {
        var f = await SeedAsync(CommercialService.CategoryVehicle, null, (Five, 1));
        f.Db.Entry(f.Service).Property(s => s.PriceUnit).CurrentValue = CommercialService.PriceUnitPerDay;
        var booking = await HoldAsync(f, Five, Five.AddDays(1), 1);
        booking.ApplyUse("provider", f.Provider.Id, Five, "start", "Giao xe", ToCollect(booking)).Should().BeTrue();
        booking.ApplyUse("traveler", f.Traveler.Id, Five, "receive", null, 0).Should().BeTrue();
        await f.Db.SaveChangesAsync();
        var handler = Changes(f, "traveler", Six);
        var proposal = new ServiceChanges("traveler", booking.Id,
            new ChangeProposal(Convert.ToBase64String(booking.RowVersion), Five, Five.AddDays(2), 1));
        (await handler.Handle(proposal, CancellationToken.None)).ErrorCode.Should().Be(ServiceChangesHandler.NoCapacity);
        f.Db.ServiceAvailability.Add(new ServiceAvailability(f.Service.Id, Five.AddDays(1), 1));
        await f.Db.SaveChangesAsync();
        (await handler.Handle(proposal, CancellationToken.None)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Vehicle_extension_into_the_next_rental_is_refused_and_a_free_extension_applies()
    {
        var f = await SeedAsync(CommercialService.CategoryVehicle, null, (Five, 1), (Five.AddHours(5), 1));
        var mine = await HoldAsync(f, Five, Five.AddHours(4), 1, 200_000);
        await HoldAsync(f, Five.AddHours(5), Five.AddHours(8), 1);
        var version = (await Changes(f, "traveler", Now).Handle(new ServiceChanges("traveler", mine.Id), CancellationToken.None)).Value.Version;

        var clash = await Changes(f, "traveler", Now).Handle(new ServiceChanges("traveler", mine.Id,
            new ChangeProposal(version, Five, Five.AddHours(6), 1, Note: "Gia hạn 2 giờ")), CancellationToken.None);
        clash.ErrorCode.Should().Be(ServiceChangesHandler.NoCapacity, "the next renter has it from +5h");
        var fits = await Changes(f, "traveler", Now).Handle(new ServiceChanges("traveler", mine.Id,
            new ChangeProposal(version, Five, Five.AddHours(5), 1, Note: "Gia hạn 1 giờ")), CancellationToken.None);
        fits.IsSuccess.Should().BeTrue(fits.ErrorMessage);
    }

    [Fact]
    public async Task Hotel_extension_without_a_room_for_the_extra_night_is_refused()
    {
        var checkIn = ServiceBooking.VietnamDateAt(new DateOnly(2026, 12, 20), ServiceBooking.HotelCheckInTime);
        var checkOut = ServiceBooking.VietnamDateAt(new DateOnly(2026, 12, 22), ServiceBooking.HotelCheckOutTime);
        var f = await SeedAsync(CommercialService.CategoryHotel, 1);
        var mine = await HoldAsync(f, checkIn, checkOut, 1, 400_000);
        await HoldAsync(f, checkOut.AddHours(2), checkOut.AddDays(1), 1);
        var version = (await Changes(f, "traveler", Now).Handle(new ServiceChanges("traveler", mine.Id), CancellationToken.None)).Value.Version;
        var result = await Changes(f, "traveler", Now).Handle(new ServiceChanges("traveler", mine.Id,
            new ChangeProposal(version, checkIn, checkOut.AddDays(1), 1, Note: "Ở thêm 1 đêm")), CancellationToken.None);
        result.ErrorCode.Should().Be(ServiceChangesHandler.NoCapacity);
        (await f.Db.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == mine.Id)).EndAtUtc.Should().Be(checkOut);
    }

    [Fact]
    public async Task Another_traveler_cannot_read_or_change_the_booking()
    {
        var f = await SeedAsync(CommercialService.CategoryRestaurant, null, (Five, 6));
        var mine = await HoldAsync(f, Five, Seven, 2);
        var stranger = new ServiceChangesHandler(f.Db, new FakeCurrentUserService { UserId = 999, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Now }, f.Locks);
        (await stranger.Handle(new ServiceChanges("traveler", mine.Id), CancellationToken.None)).IsFailure.Should().BeTrue();
    }
}