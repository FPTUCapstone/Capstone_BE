using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

/// <summary>TM-231 plan B6 (spec SB-02..SB-05, §12.2 B3-B7). <c>Now</c> is 11:00 on 03/12/2026 in Vietnam.</summary>
public sealed partial class CommercialServiceBookingHandlerTests
{
    private const long ProviderUserId = 40;
    private const long TravelerId = 50;

    [Fact]
    public async Task Hotel_request_is_normalized_to_14h_check_in_and_12h_check_out_in_Vietnam_and_billed_per_night()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture);

        // 08:00 on 10/12 VN and 20:00 on 12/12 VN: two nights.
        var result = await Submit(fixture, hotel.Id, DateTimeOffset.Parse("2026-12-10T08:00:00+07:00"),
            DateTimeOffset.Parse("2026-12-12T20:00:00+07:00"), quantity: 2);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.EstimatedAmount.Should().Be(1_200_000m * 2 * 2);
        var booking = await fixture.Database.ServiceBookings.AsNoTracking().SingleAsync();
        booking.StartAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-10T14:00:00+07:00"));
        booking.EndAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-12T12:00:00+07:00"));
        booking.Quantity.Should().Be(2);
    }

    [Fact]
    public async Task Hotel_dates_use_the_Vietnam_calendar_whatever_offset_the_client_sends()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture);

        // 18:00Z on 09/12 is 01:00 on 10/12 in Vietnam.
        var result = await Submit(fixture, hotel.Id, DateTimeOffset.Parse("2026-12-09T18:00:00Z"),
            DateTimeOffset.Parse("2026-12-11T03:00:00+00:00"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var booking = await fixture.Database.ServiceBookings.AsNoTracking().SingleAsync();
        booking.StartAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-10T14:00:00+07:00"));
        booking.EndAtUtc.Should().Be(DateTimeOffset.Parse("2026-12-11T12:00:00+07:00"));
    }

    [Theory]
    [InlineData("2026-12-10T08:00:00+07:00", null)]
    [InlineData("2026-12-10T08:00:00+07:00", "2026-12-10T23:00:00+07:00")]
    [InlineData("2026-12-10T08:00:00+07:00", "2027-01-10T08:00:00+07:00")]
    public async Task Hotel_request_needs_an_end_and_one_to_thirty_nights(string startsAt, string? endsAt)
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture);

        var result = await Submit(fixture, hotel.Id, DateTimeOffset.Parse(startsAt),
            endsAt is null ? null : DateTimeOffset.Parse(endsAt));

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidInput);
        (await fixture.Database.ServiceBookings.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Hotel_request_accepts_exactly_thirty_nights()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture);

        var result = await Submit(fixture, hotel.Id, DateTimeOffset.Parse("2026-12-10T08:00:00+07:00"),
            DateTimeOffset.Parse("2027-01-09T08:00:00+07:00"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.EstimatedAmount.Should().Be(1_200_000m * 30);
    }

    [Fact]
    public async Task Hotel_check_in_today_is_allowed_before_14h_and_refused_after_it()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture);
        var today = DateTimeOffset.Parse("2026-12-03T09:00:00+07:00");
        var tomorrow = DateTimeOffset.Parse("2026-12-04T09:00:00+07:00");

        (await Submit(fixture, hotel.Id, today, tomorrow)).IsSuccess.Should().BeTrue();

        fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(DateTimeOffset.Parse("2026-12-03T14:00:00+07:00"));
        (await Submit(fixture, hotel.Id, today, tomorrow.AddDays(1))).ErrorCode
            .Should().Be(CommercialServiceBookingHandler.PastDate);
        (await Submit(fixture, hotel.Id, today.AddDays(-1), tomorrow)).ErrorCode
            .Should().Be(CommercialServiceBookingHandler.PastDate);
    }

    [Fact]
    public async Task Hotel_rooms_cannot_exceed_the_service_capacity()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, capacity: 3);

        var result = await Submit(fixture, hotel.Id, DateTimeOffset.Parse("2026-12-10T08:00:00+07:00"),
            DateTimeOffset.Parse("2026-12-11T08:00:00+07:00"), quantity: 4);

        result.ErrorCode.Should().Be(CommercialServiceBookingHandler.QuantityUnavailable);
    }

    [Fact]
    public async Task Request_snapshots_the_service_payment_policy_and_amount_due_online()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyDeposit, 30, channelReady: true,
            price: 333_333m);

        var result = await Submit(fixture, hotel.Id, DateTimeOffset.Parse("2026-12-10T08:00:00+07:00"),
            DateTimeOffset.Parse("2026-12-11T08:00:00+07:00"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var booking = await fixture.Database.ServiceBookings.AsNoTracking().SingleAsync();
        booking.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyDeposit);
        booking.DepositPercent.Should().Be(30);
        booking.AmountDueOnline.Should().Be(99_999m);
    }

    [Fact]
    public async Task Online_policy_is_not_requestable_while_the_provider_channel_is_not_ready()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, null, channelReady: false);

        var result = await Submit(fixture, hotel.Id, DateTimeOffset.Parse("2026-12-10T08:00:00+07:00"),
            DateTimeOffset.Parse("2026-12-11T08:00:00+07:00"));

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.ChannelNotReady);
        (await fixture.Database.ServiceBookings.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Amount_due_online_below_the_gateway_minimum_is_refused()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture, CommercialService.PaymentPolicyFull, null, channelReady: true,
            price: 1_999m);

        var result = await Submit(fixture, hotel.Id, DateTimeOffset.Parse("2026-12-10T08:00:00+07:00"),
            DateTimeOffset.Parse("2026-12-11T08:00:00+07:00"));

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.AmountTooSmall);
    }

    [Fact]
    public async Task A_second_active_request_for_the_same_service_and_start_is_a_duplicate_but_a_key_replay_is_not()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture);
        var key = Guid.NewGuid();
        var start = DateTimeOffset.Parse("2026-12-10T08:00:00+07:00");
        var end = DateTimeOffset.Parse("2026-12-11T08:00:00+07:00");

        var first = await Submit(fixture, hotel.Id, start, end, key: key);
        var replay = await Submit(fixture, hotel.Id, start, end, key: key);
        // A different raw time on the same Vietnam date normalizes to the same check-in.
        var duplicate = await Submit(fixture, hotel.Id, start.AddHours(2), end);

        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        replay.Value.Should().Be(first.Value);
        duplicate.ErrorCode.Should().Be(CommercialServiceErrorCodes.DuplicateActiveRequest);
        (await fixture.Database.ServiceBookings.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task A_closed_request_does_not_block_a_new_one_for_the_same_start()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await AddHotelAsync(fixture);
        var start = DateTimeOffset.Parse("2026-12-10T08:00:00+07:00");
        var end = DateTimeOffset.Parse("2026-12-11T08:00:00+07:00");
        (await Submit(fixture, hotel.Id, start, end)).IsSuccess.Should().BeTrue();
        var booking = await fixture.Database.ServiceBookings.SingleAsync();
        booking.TryDecide(ServiceBooking.Rejected, "Full", ProviderUserId, Now).Should().BeTrue();
        await fixture.Database.SaveChangesAsync();

        (await Submit(fixture, hotel.Id, start, end)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Awaiting_payment_holds_vehicle_capacity_on_every_day_it_occupies()
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        var day1 = DateTimeOffset.Parse("2026-12-10T01:00:00Z");
        foreach (var day in new[] { day1, day1.AddDays(1), day1.AddDays(2) })
            fixture.Database.ServiceAvailability.Add(new ServiceAvailability(vehicle.Id, day, 1));
        // Another traveler's two-day rental, accepted and waiting for payment.
        fixture.AddUser(51, UserRole.Traveler, AccountStatus.Active);
        var held = ServiceBooking.CreatePendingRequest(51, vehicle.Id, day1, day1.AddDays(2), 1, 400_000m, Now,
            paymentPolicy: CommercialService.PaymentPolicyFull);
        held.TryAccept(ProviderUserId, Now).Should().BeTrue();
        fixture.Database.ServiceBookings.Add(held);
        await fixture.Database.SaveChangesAsync();

        var dayTwo = await Submit(fixture, vehicle.Id, day1.AddDays(1), day1.AddDays(1).AddHours(5));
        var dayThree = await Submit(fixture, vehicle.Id, day1.AddDays(2), day1.AddDays(2).AddHours(5));

        dayTwo.ErrorCode.Should().Be(CommercialServiceBookingHandler.QuantityUnavailable);
        dayThree.IsSuccess.Should().BeTrue(dayThree.ErrorMessage);
    }

    [Fact]
    public async Task Provider_cannot_publish_fewer_units_than_bookings_awaiting_payment_hold()
    {
        await using var fixture = await Fixture.Create();
        var vehicle = await AddVehicleAsync(fixture);
        var day = DateTimeOffset.Parse("2026-12-10T01:00:00Z");
        fixture.Database.ServiceAvailability.Add(new ServiceAvailability(vehicle.Id, day, 2));
        var held = ServiceBooking.CreatePendingRequest(TravelerId, vehicle.Id, day, null, 2, 400_000m, Now,
            paymentPolicy: CommercialService.PaymentPolicyFull);
        held.TryAccept(ProviderUserId, Now).Should().BeTrue();
        fixture.Database.ServiceBookings.Add(held);
        await fixture.Database.SaveChangesAsync();
        fixture.SetActor(ProviderUserId, nameof(UserRole.ServiceProvider));
        fixture.Database.ChangeTracker.Clear();

        var shrink = await fixture.BookingHandler().Handle(new PublishCommercialServiceSlot(vehicle.Id, day, 1), default);

        shrink.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
    }

    private async Task<Result<CommercialServiceSubmission>> Submit(Fixture fixture, long serviceId,
        DateTimeOffset startsAt, DateTimeOffset? endsAt, int quantity = 1, Guid? key = null)
    {
        fixture.SetActor(TravelerId, nameof(UserRole.Traveler));
        fixture.Database.ChangeTracker.Clear();
        var body = new SubmitServiceBookingBody(serviceId, startsAt, quantity, "Traveler", "0905123456",
            "traveler@uat.test", EndsAt: endsAt);
        return await fixture.BookingHandler().Handle(new SubmitCommercialServiceBooking(body, key ?? Guid.NewGuid()), default);
    }

    private static async Task<CommercialService> AddHotelAsync(Fixture fixture,
        string policy = CommercialService.PaymentPolicyPayAtVenue, int? percent = null, bool channelReady = false,
        decimal price = 1_200_000m, int? capacity = null)
    {
        var provider = await AddProviderAsync(fixture, CommercialService.CategoryHotel, channelReady);
        var poi = PointOfInterest.Create(PoiCategory.Create("Hotel", null), "Bien Xanh Resort", 16.05m, 108.24m,
            ProviderUserId, Now);
        fixture.Database.PointsOfInterest.Add(poi);
        await fixture.Database.SaveChangesAsync();
        fixture.Database.Set<ProviderPoiLink>().Add(ProviderPoiLink.Create(provider, poi));
        var hotel = CommercialService.Create(provider, CommercialService.CategoryHotel, "Deluxe Ocean Room", price,
            CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null,
            Now, poiId: poi.Id, capacity: capacity);
        hotel.SetPaymentPolicy(policy, percent, Now);
        fixture.Database.CommercialServices.Add(hotel);
        await fixture.Database.SaveChangesAsync();
        return hotel;
    }

    private static async Task<CommercialService> AddVehicleAsync(Fixture fixture)
    {
        var provider = await AddProviderAsync(fixture, CommercialService.CategoryVehicle, channelReady: false);
        var vehicle = CommercialService.Create(provider, CommercialService.CategoryVehicle, "Honda Vision", 200_000m,
            CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Now);
        fixture.Database.CommercialServices.Add(vehicle);
        await fixture.Database.SaveChangesAsync();
        return vehicle;
    }

    private static async Task<ServiceProvider> AddProviderAsync(Fixture fixture, string category, bool channelReady)
    {
        var providerUser = fixture.AddUser(ProviderUserId, UserRole.ServiceProvider, AccountStatus.Active);
        fixture.AddUser(TravelerId, UserRole.Traveler, AccountStatus.Active);
        var provider = ServiceProvider.Create("Bien Xanh", category, ServiceProvider.StatusActive, "partner@uat.test",
            "0905123456");
        provider.AssignAccount(providerUser);
        fixture.Database.ServiceProviders.Add(provider);
        if (channelReady) fixture.Database.OperatorPaymentChannels.Add(ReadyChannel());

        await fixture.Database.SaveChangesAsync();
        return provider;
    }

    private static OperatorPaymentChannel ReadyChannel()
    {
        var channel = OperatorPaymentChannel.Create(ProviderUserId, Now);
        channel.SetCredentialRefs("client-ref", "api-ref", "checksum-ref", "0123456789", "PARTNER", "970436", Now);
        channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Now);
        return channel;
    }
}