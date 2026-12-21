using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.ServiceProviderRequests;

/// <summary>TM-231 plan B7 (spec SB-05, P8, §12.2 B7, B8): the provider accepts a request (UC-79).</summary>
public sealed class ProviderRequestAcceptTests
{
    private const long ProviderUserId = 30;
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-03T04:00:00Z");
    private static readonly DateTimeOffset Day1 = DateTimeOffset.Parse("2026-12-10T01:00:00Z");

    [Theory]
    [InlineData(0, 8, 6, 10, false)]
    [InlineData(6, 10, 0, 8, false)]
    [InlineData(6, 10, 0, 6, true)]
    [InlineData(20, 23, 14, 22, false)]
    [InlineData(30, 34, 0, 32, false)]
    public async Task Vehicle_accept_checks_the_entire_rental(int a, int b, int c, int d, bool fits)
    {
        await using var fixture = await Fixture.Create();
        fixture.AddSlots(Day1.AddHours(a), 1);
        fixture.AddSlots(Day1.AddHours(c), 1);
        if (d - c > 24) fixture.AddSlots(Day1.AddHours(c + 24), 1);
        var first = await fixture.AddRequestAsync(11, Day1.AddHours(a), Day1.AddHours(b));
        var second = await fixture.AddRequestAsync(10, Day1.AddHours(c), Day1.AddHours(d));
        (await fixture.AcceptAsync(first)).IsSuccess.Should().BeTrue();

        var result = await fixture.AcceptAsync(second);
        result.IsSuccess.Should().Be(fits);
        if (!fits) (await fixture.StatusAsync(second)).Should().Be(ServiceBooking.PendingConfirmation);
    }

    [Fact]
    public async Task Legacy_vehicle_request_without_submission_key_cannot_bypass_a_hold()
    {
        await using var fixture = await Fixture.Create();
        fixture.AddSlots(Day1, 1);
        fixture.AddSlots(Day1.AddHours(6), 1);
        var late = await fixture.AddRequestAsync(11, Day1.AddHours(6), Day1.AddHours(10));
        (await fixture.AcceptAsync(late)).IsSuccess.Should().BeTrue();
        var early = await fixture.AddRequestAsync(10, Day1, Day1.AddHours(8), legacy: true);

        (await fixture.AcceptAsync(early)).ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
    }

    [Fact]
    public async Task Vehicle_accept_counts_peak_instead_of_sum_of_disjoint_holds()
    {
        await using var fixture = await Fixture.Create();
        fixture.AddSlots(Day1, 2);
        fixture.AddSlots(Day1.AddHours(4), 2);
        foreach (var offset in new[] { 0, 4 })
        {
            var id = await fixture.AddRequestAsync(11, Day1.AddHours(offset), Day1.AddHours(offset + 4));
            (await fixture.AcceptAsync(id)).IsSuccess.Should().BeTrue();
        }
        var spanning = await fixture.AddRequestAsync(10, Day1, Day1.AddHours(8));
        (await fixture.AcceptAsync(spanning)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Pay_at_venue_request_is_confirmed_on_accept()
    {
        await using var fixture = await Fixture.Create();
        fixture.AddSlots(Day1, 2);
        var request = await fixture.AddRequestAsync(10, Day1, null);

        var result = await fixture.AcceptAsync(request);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(ServiceBooking.Confirmed);
    }

    [Fact]
    public async Task Multi_day_accept_is_refused_when_a_later_day_is_already_held()
    {
        await using var fixture = await Fixture.Create();
        fixture.AddSlots(Day1, 1);
        fixture.AddSlots(Day1.AddDays(1), 1);
        var dayTwo = await fixture.AddRequestAsync(11, Day1.AddDays(1), null);
        (await fixture.AcceptAsync(dayTwo)).IsSuccess.Should().BeTrue();
        // Two-day rental: occupies Day1 and Day1 + 1.
        var twoDays = await fixture.AddRequestAsync(10, Day1, Day1.AddHours(47));

        var result = await fixture.AcceptAsync(twoDays);

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
        (await fixture.StatusAsync(twoDays)).Should().Be(ServiceBooking.PendingConfirmation);
    }

    [Fact]
    public async Task Prepaid_request_waits_for_payment_after_accept()
    {
        await using var fixture = await Fixture.Create(CommercialService.PaymentPolicyFull, channelStatus: OperatorPaymentChannel.StatusReady);
        fixture.AddSlots(Day1, 1);
        var request = await fixture.AddRequestAsync(10, Day1, null);

        var result = await fixture.AcceptAsync(request);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(ServiceBooking.AwaitingPayment);
        var stored = await fixture.Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == request);
        stored.PaymentDeadlineUtc.Should().Be(Now.AddHours(24));
    }

    [Theory]
    [InlineData(OperatorPaymentChannel.StatusDisabled)]
    [InlineData(OperatorPaymentChannel.StatusConnectionError)]
    public async Task Prepaid_accept_rechecks_the_provider_channel(string channelStatus)
    {
        await using var fixture = await Fixture.Create(CommercialService.PaymentPolicyFull, channelStatus: OperatorPaymentChannel.StatusReady);
        fixture.AddSlots(Day1, 1);
        var request = await fixture.AddRequestAsync(10, Day1, null);
        await fixture.SetChannelStatusAsync(channelStatus);

        var result = await fixture.AcceptAsync(request);

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.ChannelNotReady);
        (await fixture.StatusAsync(request)).Should().Be(ServiceBooking.PendingConfirmation);
    }

    [Fact]
    public async Task A_prepaid_request_inside_its_last_half_hour_expires_instead_of_leaving_too_little_time_to_pay()
    {
        await using var fixture = await Fixture.Create(CommercialService.PaymentPolicyFull, channelStatus: OperatorPaymentChannel.StatusReady);
        var soon = Now.AddMinutes(29);
        fixture.AddSlots(soon, 1);
        var request = await fixture.AddRequestAsync(10, soon, null);

        var result = await fixture.AcceptAsync(request);

        // TM-253 (D4): the response deadline (start − 30 min) passed, so the traveler is never asked to pay in < 30 min.
        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
        (await fixture.StatusAsync(request)).Should().Be(ServiceBooking.Expired);
    }

    [Fact]
    public async Task A_booking_awaiting_payment_holds_the_last_unit_against_another_accept()
    {
        await using var fixture = await Fixture.Create(CommercialService.PaymentPolicyFull, channelStatus: OperatorPaymentChannel.StatusReady);
        fixture.AddSlots(Day1, 1);
        var first = await fixture.AddRequestAsync(10, Day1, null);
        var second = await fixture.AddRequestAsync(11, Day1, null);

        (await fixture.AcceptAsync(first)).Value.Status.Should().Be(ServiceBooking.AwaitingPayment);
        var result = await fixture.AcceptAsync(second);

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
    }

    [Fact]
    public async Task Hotel_accept_does_not_need_a_published_slot()
    {
        await using var fixture = await Fixture.Create();
        var hotel = await fixture.AddHotelAsync();
        var request = await fixture.AddRequestAsync(10, Day1, Day1.AddDays(2), hotel.Id);

        var result = await fixture.AcceptAsync(request);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(ServiceBooking.Confirmed);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public ApplicationDbContext Database { get; } = new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Mock<IApplicationDbContext> Port { get; } = new();
        public Mock<ICurrentUserService> Current { get; } = new();
        public Mock<IDateTimeProvider> Clock { get; } = new();
        public Mock<IServiceProviderRequestLock> Lock { get; } = new();
        public CommercialService Vehicle { get; private set; } = null!;
        private ServiceProvider Provider { get; set; } = null!;

        public static async Task<Fixture> Create(string policy = CommercialService.PaymentPolicyPayAtVenue,
            string? channelStatus = null)
        {
            var fixture = new Fixture();
            var db = fixture.Database;
            var providerUser = new User
            {
                Id = ProviderUserId,
                FullName = "Provider",
                Role = UserRole.ServiceProvider,
                Status = AccountStatus.Active,
            };
            db.Users.AddRange(providerUser,
                new User { Id = 10, FullName = "Traveler A", Email = "a@example.test", Status = AccountStatus.Active },
                new User { Id = 11, FullName = "Traveler B", Email = "b@example.test", Status = AccountStatus.Active });
            fixture.Provider = ServiceProvider.Create("Da Nang Ride", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
            fixture.Provider.AssignAccount(providerUser);
            db.ServiceProviders.Add(fixture.Provider);
            fixture.Vehicle = CommercialService.Create(fixture.Provider, CommercialService.CategoryVehicle, "Honda Vision",
                200_000m, CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true,
                null, null, null, Now);
            fixture.Vehicle.SetPaymentPolicy(policy, null, Now);
            db.CommercialServices.Add(fixture.Vehicle);
            if (channelStatus is not null)
            {
                var channel = OperatorPaymentChannel.Create(ProviderUserId, Now);
                channel.SetCredentialRefs("client-ref", "api-ref", "checksum-ref", "0123456789", "PARTNER", "970436", Now);
                channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Now);
                db.OperatorPaymentChannels.Add(channel);
            }

            await db.SaveChangesAsync();
            fixture.Current.SetupGet(current => current.UserId).Returns(ProviderUserId);
            fixture.Current.SetupGet(current => current.Role).Returns(nameof(UserRole.ServiceProvider));
            fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(Now);
            fixture.Port.SetupGet(port => port.Users).Returns(db.Users);
            fixture.Port.SetupGet(port => port.ServiceProviders).Returns(db.ServiceProviders);
            fixture.Port.SetupGet(port => port.CommercialServices).Returns(db.CommercialServices);
            fixture.Port.SetupGet(port => port.ServiceBookings).Returns(db.ServiceBookings);
            fixture.Port.SetupGet(port => port.ServiceAvailability).Returns(db.ServiceAvailability);
            fixture.Port.SetupGet(port => port.OperatorPaymentChannels).Returns(db.OperatorPaymentChannels);
            fixture.Port.SetupGet(port => port.ProviderPoiLinks).Returns(db.Set<ProviderPoiLink>());
            fixture.Port.SetupGet(port => port.ServiceProviderRequestOperations).Returns(db.Set<ServiceProviderRequestOperation>());
            fixture.Port.SetupGet(port => port.AuditLogs).Returns(db.AuditLogs);
            fixture.Port.SetupGet(port => port.Notifications).Returns(db.Notifications);
            fixture.Port.Setup(port => port.SaveChangesAsync(It.IsAny<CancellationToken>()))
                .Returns((CancellationToken token) => db.SaveChangesAsync(token));
            fixture.Port.Setup(port => port.ClearTrackedEntities()).Callback(() => db.ChangeTracker.Clear());
            fixture.Port.Setup(port => port.ExecuteInTransactionAsync(
                    It.IsAny<Func<CancellationToken, Task<Result<ProviderRequestDetail>>>>(), It.IsAny<CancellationToken>()))
                .Returns((Func<CancellationToken, Task<Result<ProviderRequestDetail>>> action, CancellationToken token) =>
                    action(token));
            return fixture;
        }

        public void AddSlots(DateTimeOffset startsAt, int quantity)
        {
            Database.ServiceAvailability.Add(new ServiceAvailability(Vehicle.Id, startsAt, quantity));
            Database.SaveChanges();
        }

        public async Task<long> AddRequestAsync(long travelerId, DateTimeOffset startsAt, DateTimeOffset? endsAt,
            long? serviceId = null, bool legacy = false)
        {
            var service = await Database.CommercialServices.AsNoTracking().SingleAsync(item => item.Id == (serviceId ?? Vehicle.Id));
            var units = endsAt is DateTimeOffset end && service.PriceUnit == CommercialService.PriceUnitPerDay
                ? Math.Max(1, (int)Math.Ceiling((end - startsAt).TotalHours / 24.0)) : 1;
            var booking = ServiceBooking.CreatePendingRequest(travelerId, service.Id, startsAt, endsAt, 1,
                service.PriceAmount * units, Now, paymentPolicy: service.PaymentPolicy, depositPercent: service.DepositPercent);
            if (!legacy) booking.SetSubmission(Guid.NewGuid(), new string('a', 64), "Traveler", "0905123456", "t@example.test");
            typeof(ServiceBooking).GetProperty(nameof(ServiceBooking.RowVersion))!.SetValue(booking, new byte[8]);
            Database.ServiceBookings.Add(booking);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
            return booking.Id;
        }

        public async Task<CommercialService> AddHotelAsync()
        {
            var hotelProvider = ServiceProvider.Create("Stay", CommercialService.CategoryHotel, ServiceProvider.StatusActive);
            hotelProvider.AssignAccount(await Database.Users.SingleAsync(user => user.Id == ProviderUserId));
            var poi = PointOfInterest.Create(PoiCategory.Create("Hotel", null), "Stay", 16, 108, ProviderUserId, Now);
            Database.ServiceProviders.Add(hotelProvider);
            Database.PointsOfInterest.Add(poi);
            await Database.SaveChangesAsync();
            Database.Set<ProviderPoiLink>().Add(ProviderPoiLink.Create(hotelProvider, poi));
            var hotel = CommercialService.Create(hotelProvider, CommercialService.CategoryHotel, "Deluxe", 900_000m,
                CommercialService.PriceUnitPerNight, CommercialService.AvailabilityAvailable, "VND", true, null, null, null,
                Now, poiId: poi.Id);
            Database.CommercialServices.Add(hotel);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
            return hotel;
        }

        public async Task SetChannelStatusAsync(string status)
        {
            var channel = await Database.OperatorPaymentChannels.SingleAsync();
            if (status == OperatorPaymentChannel.StatusDisabled) channel.Disable(Now);
            else channel.MarkConnectionError(Now);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
        }

        public async Task<Result<ProviderRequestDetail>> AcceptAsync(long bookingId)
        {
            Database.ChangeTracker.Clear();
            var booking = await Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == bookingId);
            var handler = new DecideServiceProviderRequestHandler(Port.Object, Current.Object,
                new ProviderRequestMutationService(Port.Object, Lock.Object, Clock.Object));
            return await handler.Handle(new DecideServiceProviderRequest(bookingId, ServiceBooking.Confirmed, null,
                Convert.ToBase64String(booking.RowVersion), Guid.NewGuid()), default);
        }

        public async Task<string> StatusAsync(long bookingId) =>
            (await Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == bookingId)).Status;

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}