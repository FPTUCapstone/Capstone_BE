using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Booking;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.CommercialServices;

public sealed partial class CommercialServiceBookingHandlerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-03T04:00:00Z");

    [Fact]
    public async Task DirectProviderVehicleService_WithoutPoi_AllowsListingPublishingAvailabilityBookingAndProviderOwnership()
    {
        await using var fixture = await Fixture.Create();
        var providerUser = fixture.AddUser(30, UserRole.ServiceProvider, AccountStatus.Active);
        var otherProviderUser = fixture.AddUser(31, UserRole.ServiceProvider, AccountStatus.Active);
        var travelerUser = fixture.AddUser(10, UserRole.Traveler, AccountStatus.Active);

        var provider = ServiceProvider.Create("Hoang Gia Rent Bike", CommercialService.CategoryVehicle, ServiceProvider.StatusActive, "bike@uat.test", "0905123456");
        SetUserId(provider, providerUser.Id);
        var otherProvider = ServiceProvider.Create("Other Bike", CommercialService.CategoryVehicle, ServiceProvider.StatusActive, "other@uat.test", "0905999999");
        SetUserId(otherProvider, otherProviderUser.Id);

        var vehicle = CommercialService.Create(
            provider,
            CommercialService.CategoryVehicle,
            "Honda Vision 110cc",
            150_000m,
            CommercialService.PriceUnitPerDay,
            CommercialService.AvailabilityAvailable,
            "VND",
            priceIncludesTax: true,
            refundableDepositAmount: 500_000m,
            coverImageUrl: null,
            attributesJson: null,
            lastUpdatedAtUtc: Now,
            poiId: null);

        var itinerary = Itinerary.CreateManual(
            travelerUser.Id,
            "Da Nang Trip",
            Itinerary.ActiveStatus,
            Now);

        fixture.Database.ServiceProviders.AddRange(provider, otherProvider);
        fixture.Database.CommercialServices.Add(vehicle);
        fixture.Database.Itineraries.Add(itinerary);
        await fixture.Database.SaveChangesAsync();

        var startsAt = Now.AddDays(1);
        var endsAt = startsAt.AddHours(24);

        // 1. Owning provider sees direct vehicle service and publishes slot
        fixture.SetActor(providerUser.Id, nameof(UserRole.ServiceProvider));
        var providerOptions = await fixture.BookingHandler().Handle(new ListBookableServiceOptions(ForProvider: true), default);
        providerOptions.IsSuccess.Should().BeTrue();
        providerOptions.Value.Should().ContainSingle(item => item.Id == vehicle.Id);

        var published = await fixture.BookingHandler().Handle(new PublishCommercialServiceSlot(vehicle.Id, startsAt, 3), default);
        published.IsSuccess.Should().BeTrue();
        published.Value.Quantity.Should().Be(3);

        // 2. Another provider cannot publish slots for someone else's direct service
        fixture.SetActor(otherProviderUser.Id, nameof(UserRole.ServiceProvider));
        var otherPublish = await fixture.BookingHandler().Handle(new PublishCommercialServiceSlot(vehicle.Id, startsAt, 1), default);
        otherPublish.IsFailure.Should().BeTrue();
        otherPublish.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);

        // 3. Public traveler checks availability -> 200 with published slot
        fixture.SetActor(null, null);
        var publicSlots = await fixture.BookingHandler().Handle(new ListCommercialServiceSlots(vehicle.Id, ForProvider: false, Now, Now.AddDays(7)), default);
        publicSlots.IsSuccess.Should().BeTrue();
        publicSlots.Value.Should().ContainSingle(slot => slot.StartsAt == startsAt && slot.RemainingQuantity == 3);

        // 4. Traveler submits booking request -> PendingConfirmation
        fixture.SetActor(travelerUser.Id, nameof(UserRole.Traveler));
        var submitted = await fixture.BookingHandler().Handle(
            new SubmitCommercialServiceBooking(
                new SubmitServiceBookingBody(
                    vehicle.Id,
                    startsAt,
                    1,
                    "Nguyen Van A",
                    "0905123456",
                    "a@uat.test",
                    "Need 2 helmets",
                    itinerary.Id,
                    endsAt),
                Guid.NewGuid()),
            default);
        submitted.IsSuccess.Should().BeTrue();
        submitted.Value.Status.Should().Be(ServiceBooking.PendingConfirmation);

        // 5. Owning provider sees booking in inbox; other provider sees 0
        fixture.SetActor(providerUser.Id, nameof(UserRole.ServiceProvider));
        var inbox = await fixture.ListProviderRequestsHandler().Handle(new ListServiceProviderRequests(), default);
        inbox.IsSuccess.Should().BeTrue();
        inbox.Value.TotalCount.Should().Be(1);
        inbox.Value.Items.Single().Id.Should().Be(submitted.Value.Id);

        fixture.SetActor(otherProviderUser.Id, nameof(UserRole.ServiceProvider));
        var otherInbox = await fixture.ListProviderRequestsHandler().Handle(new ListServiceProviderRequests(), default);
        otherInbox.IsSuccess.Should().BeTrue();
        otherInbox.Value.TotalCount.Should().Be(0);
    }

    [Theory]
    [InlineData("no_user")]
    [InlineData("locked")]
    [InlineData("must_change_password")]
    public async Task DirectProviderVehicleService_WithIneligibleProviderAccount_ReturnsNotFoundOnPublicAvailability(string scenario)
    {
        await using var fixture = await Fixture.Create();
        var provider = ServiceProvider.Create("Bike Shop", CommercialService.CategoryVehicle, ServiceProvider.StatusActive, "bike@uat.test", "0905123456");
        if (scenario != "no_user")
        {
            var user = fixture.AddUser(
                32,
                UserRole.ServiceProvider,
                scenario == "locked" ? AccountStatus.Locked : AccountStatus.Active,
                mustChangePassword: scenario == "must_change_password");
            SetUserId(provider, user.Id);
        }

        var vehicle = CommercialService.Create(
            provider,
            CommercialService.CategoryVehicle,
            "Honda Wave 110cc",
            120_000m,
            CommercialService.PriceUnitPerDay,
            CommercialService.AvailabilityAvailable,
            "VND",
            priceIncludesTax: true,
            refundableDepositAmount: null,
            coverImageUrl: null,
            attributesJson: null,
            lastUpdatedAtUtc: Now,
            poiId: null);

        fixture.Database.ServiceProviders.Add(provider);
        fixture.Database.CommercialServices.Add(vehicle);
        await fixture.Database.SaveChangesAsync();

        var result = await fixture.BookingHandler().Handle(
            new ListCommercialServiceSlots(vehicle.Id, ForProvider: false, Now, Now.AddDays(7)),
            default);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
    }

    [Fact]
    public async Task HotelService_EvenWhenLinkedToActiveProvider_IsRejectedFromSlotAvailabilityAndPublishing()
    {
        await using var fixture = await Fixture.Create();
        var providerUser = fixture.AddUser(40, UserRole.ServiceProvider, AccountStatus.Active);
        var provider = ServiceProvider.Create("Bien Xanh Hotel", CommercialService.CategoryHotel, ServiceProvider.StatusActive, "hotel@uat.test", "0905123456");
        SetUserId(provider, providerUser.Id);
        var poi = PointOfInterest.Create(PoiCategory.Create("Hotel", null), "Bien Xanh Resort", 16.05m, 108.24m, providerUser.Id, Now);
        fixture.Database.ServiceProviders.Add(provider);
        fixture.Database.PointsOfInterest.Add(poi);
        await fixture.Database.SaveChangesAsync();

        fixture.Database.Set<ProviderPoiLink>().Add(ProviderPoiLink.Create(provider, poi));
        var hotelRoom = CommercialService.Create(
            provider,
            CommercialService.CategoryHotel,
            "Deluxe Ocean Room",
            1_200_000m,
            CommercialService.PriceUnitPerNight,
            CommercialService.AvailabilityAvailable,
            "VND",
            priceIncludesTax: true,
            refundableDepositAmount: null,
            coverImageUrl: null,
            attributesJson: null,
            lastUpdatedAtUtc: Now,
            poiId: poi.Id);
        fixture.Database.CommercialServices.Add(hotelRoom);
        await fixture.Database.SaveChangesAsync();

        fixture.SetActor(null, null);
        var publicSlots = await fixture.BookingHandler().Handle(
            new ListCommercialServiceSlots(hotelRoom.Id, ForProvider: false, Now, Now.AddDays(7)),
            default);
        publicSlots.IsFailure.Should().BeTrue();
        publicSlots.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);

        fixture.SetActor(providerUser.Id, nameof(UserRole.ServiceProvider));
        var providerSlots = await fixture.BookingHandler().Handle(
            new ListCommercialServiceSlots(hotelRoom.Id, ForProvider: true, Now, Now.AddDays(7)),
            default);
        providerSlots.IsFailure.Should().BeTrue();
        providerSlots.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);

        var publish = await fixture.BookingHandler().Handle(
            new PublishCommercialServiceSlot(hotelRoom.Id, Now.AddDays(1), 5),
            default);
        publish.IsFailure.Should().BeTrue();
        publish.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
    }

    private static void SetUserId(ServiceProvider provider, long userId) =>
        typeof(ServiceProvider).GetProperty(nameof(ServiceProvider.UserId))!.SetValue(provider, (long?)userId);

    private sealed class Fixture : IAsyncDisposable
    {
        public ApplicationDbContext Database { get; } = new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Mock<IApplicationDbContext> Port { get; } = new();
        public Mock<ICurrentUserService> Current { get; } = new();
        public Mock<IDateTimeProvider> Clock { get; } = new();
        public Mock<IServiceProviderRequestLock> Lock { get; } = new();

        public static Task<Fixture> Create()
        {
            var f = new Fixture();
            var db = f.Database;
            f.Clock.SetupGet(clock => clock.UtcNow).Returns(Now);
            f.Port.SetupGet(p => p.Users).Returns(db.Users);
            f.Port.SetupGet(p => p.ServiceProviders).Returns(db.ServiceProviders);
            f.Port.SetupGet(p => p.CommercialServices).Returns(db.CommercialServices);
            f.Port.SetupGet(p => p.ServiceAvailability).Returns(db.ServiceAvailability);
            f.Port.SetupGet(p => p.ServiceBookings).Returns(db.ServiceBookings);
            f.Port.SetupGet(p => p.ProviderPoiLinks).Returns(db.Set<ProviderPoiLink>());
            f.Port.SetupGet(p => p.PointsOfInterest).Returns(db.PointsOfInterest);
            f.Port.SetupGet(p => p.Itineraries).Returns(db.Itineraries);
            f.Port.SetupGet(p => p.OperatorPaymentChannels).Returns(db.OperatorPaymentChannels);
            f.Port.SetupGet(p => p.ServicePaymentAttempts).Returns(db.ServicePaymentAttempts);
            f.Port.SetupGet(p => p.AuditLogs).Returns(db.AuditLogs);
            f.Port.SetupGet(p => p.Notifications).Returns(db.Notifications);
            f.Port.Setup(p => p.SaveChangesAsync(It.IsAny<CancellationToken>()))
                .Returns((CancellationToken ct) => db.SaveChangesAsync(ct));
            f.Port.Setup(p => p.ExecuteInTransactionAsync(
                    It.IsAny<Func<CancellationToken, Task<Result<CommercialServiceSlot>>>>(),
                    It.IsAny<CancellationToken>()))
                .Returns((Func<CancellationToken, Task<Result<CommercialServiceSlot>>> action, CancellationToken ct) => action(ct));
            f.Port.Setup(p => p.ExecuteInTransactionAsync(
                    It.IsAny<Func<CancellationToken, Task<Result<CommercialServiceSubmission>>>>(),
                    It.IsAny<CancellationToken>()))
                .Returns((Func<CancellationToken, Task<Result<CommercialServiceSubmission>>> action, CancellationToken ct) => action(ct));
            f.Port.Setup(p => p.ExecuteWithSerializableReadsAsync(
                    It.IsAny<Func<CancellationToken, Task<CommercialService?>>>(),
                    It.IsAny<CancellationToken>()))
                .Returns((Func<CancellationToken, Task<CommercialService?>> action, CancellationToken ct) => action(ct));
            return Task.FromResult(f);
        }

        public User AddUser(long id, UserRole role, AccountStatus status, bool mustChangePassword = false)
        {
            var user = new User
            {
                Id = id,
                Email = $"user{id}@uat.test",
                FullName = $"User {id}",
                Role = role,
                Status = status,
                MustChangePassword = mustChangePassword,
                CreatedAtUtc = Now,
                UpdatedAtUtc = Now,
            };
            Database.Users.Add(user);
            return user;
        }

        public void SetActor(long? userId, string? role)
        {
            Current.SetupGet(c => c.UserId).Returns(userId);
            Current.SetupGet(c => c.Role).Returns(role);
        }

        public CommercialServiceBookingHandler BookingHandler() =>
            new(Port.Object, Current.Object, Clock.Object, Lock.Object);

        public ListServiceProviderRequestsHandler ListProviderRequestsHandler() =>
            new(Port.Object, Current.Object);

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}