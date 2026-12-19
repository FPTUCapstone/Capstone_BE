using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Booking;

/// <summary>
/// A reservation holds its table for its whole duration: capacity is checked at every instant the request overlaps,
/// not only at its start, and an open-ended restaurant reservation holds the default two hours.
/// </summary>
public sealed class RestaurantOverlapCapacityTests
{
    // 17:00, 18:00, 19:00 Vietnam on 20/12/2026; "now" is a day earlier.
    private static readonly DateTimeOffset Five = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Six = Five.AddHours(1);
    private static readonly DateTimeOffset Seven = Five.AddHours(2);
    private static readonly DateTimeOffset Now = Five.AddDays(-1);

    private sealed record Fixture(TestDbContext Db, CommercialService Service, User Provider, Itinerary Itinerary,
        User Traveler, IServiceProviderRequestLock Locks);

    private static async Task<Fixture> SeedAsync(string category = CommercialService.CategoryRestaurant)
    {
        var db = TestDbContext.Create();
        var providerUser = new User { FullName = "Owner", Email = "owner@example.test", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
        var traveler = new User { FullName = "Guest", Email = "guest@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active };
        db.Users.AddRange(providerUser, traveler);
        await db.SaveChangesAsync();
        var provider = ServiceProvider.Create("Quán Biển", category, ServiceProvider.StatusActive);
        provider.AssignAccount(providerUser);
        db.ServiceProviders.Add(provider);
        var service = CommercialService.Create(provider, category, "Bàn tối", 200_000m,
            category == CommercialService.CategoryRestaurant ? CommercialService.PriceUnitPerPerson : CommercialService.PriceUnitPerItem,
            CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Now.AddDays(-10));
        db.CommercialServices.Add(service);
        await db.SaveChangesAsync();
        db.ServiceAvailability.AddRange(new ServiceAvailability(service.Id, Five, 6),
            new ServiceAvailability(service.Id, Six, 6), new ServiceAvailability(service.Id, Seven, 6));
        var itinerary = Itinerary.CreateManual(traveler.Id, null, Itinerary.ActiveStatus, Now.AddDays(-1));
        db.Itineraries.Add(itinerary);
        await db.SaveChangesAsync();
        var locks = new Mock<IServiceProviderRequestLock>();
        locks.Setup(l => l.AcquireOperationAsync(It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        locks.Setup(l => l.AcquireAvailabilityAsync(It.IsAny<long>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        return new(db, service, providerUser, itinerary, traveler, locks.Object);
    }

    private static async Task HoldAsync(Fixture f, DateTimeOffset start, DateTimeOffset? end, int quantity)
    {
        var held = ServiceBooking.CreatePendingRequest(f.Traveler.Id, f.Service.Id, start, end, quantity, 1m, Now.AddHours(-2));
        held.SetSubmission(Guid.NewGuid(), new string('a', 64), "Guest", "0905123456", "guest@example.test");
        held.TryDecide(ServiceBooking.Confirmed, null, f.Provider.Id, Now.AddHours(-1)).Should().BeTrue();
        f.Db.ServiceBookings.Add(held);
        await f.Db.SaveChangesAsync();
    }

    private static Task<TripMate.Application.Common.Models.Result<CommercialServiceSubmission>> SubmitAsync(Fixture f,
        DateTimeOffset start, DateTimeOffset? end, int quantity)
    {
        var handler = new CommercialServiceBookingHandler(f.Db,
            new FakeCurrentUserService { UserId = f.Traveler.Id, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Now }, f.Locks);
        var body = new SubmitServiceBookingBody(f.Service.Id, start, quantity, "Guest", "0905123456",
            "guest@example.test", ItineraryId: f.Itinerary.Id, EndsAt: end);
        return handler.Handle(new SubmitCommercialServiceBooking(body, Guid.NewGuid()), CancellationToken.None);
    }

    [Fact]
    public async Task Publishing_cannot_drop_seats_held_by_a_legacy_reservation_until_its_default_end()
    {
        var f = await SeedAsync();
        await HoldAsync(f, Five, null, 4);
        var handler = new CommercialServiceBookingHandler(f.Db,
            new FakeCurrentUserService { UserId = f.Provider.Id, Role = nameof(UserRole.ServiceProvider) },
            new FakeDateTimeProvider { UtcNow = Now }, f.Locks);
        var reduction = await handler.Handle(new PublishCommercialServiceSlot(f.Service.Id, Six, 3), default);
        reduction.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
        (await handler.Handle(new PublishCommercialServiceSlot(f.Service.Id, Seven, 0), default)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Calendar_rejects_dates_without_room_for_the_overlap_window()
    {
        var f = await SeedAsync();
        var handler = new CommercialServiceBookingHandler(f.Db,
            new FakeCurrentUserService { UserId = f.Traveler.Id, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider { UtcNow = Now }, f.Locks);
        var first = DateTimeOffset.MinValue;
        var last = DateTimeOffset.MaxValue;
        (await handler.Handle(new ListCommercialServiceSlots(f.Service.Id, false, first, first.AddDays(1)), default))
            .IsFailure.Should().BeTrue();
        (await handler.Handle(new ListCommercialServiceSlots(f.Service.Id, false, last.AddDays(-31), last), default))
            .IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Earlier_request_overlapping_a_later_held_reservation_is_counted_against_it()
    {
        var f = await SeedAsync();
        await HoldAsync(f, Six, Six.AddHours(2), 4);

        var tooMany = await SubmitAsync(f, Five, Seven, 4);
        tooMany.IsFailure.Should().BeTrue("18:00–19:00 would seat 8 of 6");
        tooMany.ErrorCode.Should().Be(CommercialServiceBookingHandler.QuantityUnavailable);

        (await SubmitAsync(f, Five, Seven, 2)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Open_ended_restaurant_request_is_stored_and_checked_with_the_default_two_hours()
    {
        var f = await SeedAsync();
        await HoldAsync(f, Six, Six.AddHours(2), 4);

        (await SubmitAsync(f, Five, null, 3)).ErrorCode.Should().Be(CommercialServiceBookingHandler.QuantityUnavailable);
        var ok = await SubmitAsync(f, Five, null, 2);
        ok.IsSuccess.Should().BeTrue();
        var stored = await f.Db.ServiceBookings.AsNoTracking().SingleAsync(b => b.Id == ok.Value.Id);
        stored.EndAtUtc.Should().Be(Five.AddHours(2));
        stored.ReadUse()!.Restaurant.Should().BeTrue();
    }

    [Fact]
    public async Task Legacy_open_ended_reservation_still_holds_its_table_for_two_hours()
    {
        var f = await SeedAsync();
        await HoldAsync(f, Five, null, 5);

        (await SubmitAsync(f, Six, Seven, 2)).ErrorCode.Should().Be(CommercialServiceBookingHandler.QuantityUnavailable);
        (await SubmitAsync(f, Seven, Seven.AddHours(1), 6)).IsSuccess.Should().BeTrue("the legacy hold ended at 19:00");
    }

    [Fact]
    public async Task Back_to_back_reservations_do_not_overlap()
    {
        var f = await SeedAsync();
        await HoldAsync(f, Five, Six, 6);

        (await SubmitAsync(f, Six, Seven, 6)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Hourly_vehicle_window_counts_a_rental_that_starts_inside_it()
    {
        var f = await SeedAsync(CommercialService.CategoryVehicle);
        await HoldAsync(f, Six, Seven.AddHours(1), 6);

        (await SubmitAsync(f, Five, Seven, 1)).ErrorCode.Should().Be(CommercialServiceBookingHandler.QuantityUnavailable);
        (await SubmitAsync(f, Five, Six, 6)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Accept_and_reinstate_check_takes_the_service_lock_before_slot_locks_and_sees_later_holds()
    {
        // Accept and payment reinstatement call the same check; a pending request does not hold capacity itself.
        var f = await SeedAsync();
        var pending = await SubmitAsync(f, Five, Seven, 4);
        pending.IsSuccess.Should().BeTrue();
        await HoldAsync(f, Six, Six.AddHours(2), 4);
        var order = new List<DateTimeOffset>();
        var locks = new Mock<IServiceProviderRequestLock>();
        locks.Setup(l => l.AcquireAvailabilityAsync(It.IsAny<long>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Callback<long, DateTimeOffset, CancellationToken>((_, at, _) => order.Add(at)).Returns(Task.CompletedTask);

        var result = await ServiceCapacity.CheckAsync(f.Db, locks.Object, f.Service, Five, Seven, 4, CancellationToken.None);

        result.Should().Be(ServiceCapacityResult.Full);
        order.First().Should().Be(ServiceCapacity.ServiceWideLockInstant);
        (await ServiceCapacity.CheckAsync(f.Db, locks.Object, f.Service, Five, Seven, 2, CancellationToken.None))
            .Should().Be(ServiceCapacityResult.Fits);
        (await ServiceCapacity.CheckAsync(f.Db, locks.Object, f.Service, Five.AddMinutes(30), Seven, 1, CancellationToken.None))
            .Should().Be(ServiceCapacityResult.NoSlot, "17:30 is not a published slot");
    }
}