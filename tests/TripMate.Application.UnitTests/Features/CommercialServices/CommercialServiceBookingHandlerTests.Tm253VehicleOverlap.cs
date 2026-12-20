using FluentAssertions;

using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

public sealed partial class CommercialServiceBookingHandlerTests
{
    [Fact]
    public async Task Vehicle_capacity_is_scoped_to_the_service_even_with_the_same_provider()
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        var other = CommercialService.Create(vehicle.Provider, CommercialService.CategoryVehicle, "Honda Air Blade",
            200_000m, CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true,
            null, null, null, Now);
        fixture.Database.CommercialServices.Add(other);
        await fixture.Database.SaveChangesAsync();
        var start = DateTimeOffset.Parse("2026-12-10T01:00:00Z");
        fixture.Database.ServiceAvailability.AddRange(new ServiceAvailability(vehicle.Id, start, 1),
            new ServiceAvailability(other.Id, start, 1));
        fixture.AddUser(51, UserRole.Traveler, AccountStatus.Active);
        var held = ServiceBooking.CreatePendingRequest(51, other.Id, start, start.AddHours(8), 1, 200_000m, Now);
        held.TryAccept(ProviderUserId, Now).Should().BeTrue();
        fixture.Database.ServiceBookings.Add(held);
        await fixture.Database.SaveChangesAsync();

        var result = await Submit(fixture, vehicle.Id, start, start.AddHours(8));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task Vehicle_slot_cannot_shrink_below_the_peak_during_an_existing_rental()
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        var start = DateTimeOffset.Parse("2026-12-10T01:00:00Z");
        fixture.AddUser(51, UserRole.Traveler, AccountStatus.Active);
        foreach (var (offset, traveler) in new[] { (0, TravelerId), (6, 51) })
        {
            var pickup = start.AddHours(offset);
            fixture.Database.ServiceAvailability.Add(new ServiceAvailability(vehicle.Id, pickup, 2));
            var held = ServiceBooking.CreatePendingRequest(traveler, vehicle.Id, pickup, pickup.AddHours(8), 1, 200_000m, Now);
            held.TryAccept(ProviderUserId, Now).Should().BeTrue();
            fixture.Database.ServiceBookings.Add(held);
        }
        await fixture.Database.SaveChangesAsync();
        fixture.SetActor(ProviderUserId, nameof(UserRole.ServiceProvider));
        fixture.Database.ChangeTracker.Clear();

        var result = await fixture.BookingHandler().Handle(new PublishCommercialServiceSlot(vehicle.Id, start, 1), default);

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
    }

    [Theory]
    [InlineData(6, 10, 1, 1, 1, 1, false)]
    [InlineData(6, 10, 1, 2, 1, 1, false)]
    [InlineData(6, 10, 2, 1, 1, 1, false)]
    [InlineData(6, 10, 2, 2, 1, 1, true)]
    [InlineData(8, 10, 1, 1, 1, 1, true)]
    [InlineData(6, null, 1, 1, 1, 1, false)]
    [InlineData(6, 10, 3, 3, 2, 2, false)]
    [InlineData(6, 10, 4, 4, 2, 2, true)]
    public async Task Vehicle_submit_respects_later_prepaid_hold(int offset, int? end,
        int firstCapacity, int laterCapacity, int heldQuantity, int requestedQuantity, bool fits)
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        var start = DateTimeOffset.Parse("2026-12-10T01:00:00Z");
        fixture.Database.ServiceAvailability.AddRange(new ServiceAvailability(vehicle.Id, start, firstCapacity),
            new ServiceAvailability(vehicle.Id, start.AddHours(offset), laterCapacity));
        fixture.AddUser(51, UserRole.Traveler, AccountStatus.Active);
        var held = ServiceBooking.CreatePendingRequest(51, vehicle.Id, start.AddHours(offset),
            end.HasValue ? start.AddHours(end.Value) : null, heldQuantity, 200_000m * heldQuantity, Now,
            paymentPolicy: CommercialService.PaymentPolicyFull);
        held.TryAccept(ProviderUserId, Now).Should().BeTrue();
        fixture.Database.ServiceBookings.Add(held);
        await fixture.Database.SaveChangesAsync();

        var result = await Submit(fixture, vehicle.Id, start, start.AddHours(8), requestedQuantity);

        if (fits) result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        else result.ErrorCode.Should().Be(CommercialServiceBookingHandler.QuantityUnavailable);
    }
}