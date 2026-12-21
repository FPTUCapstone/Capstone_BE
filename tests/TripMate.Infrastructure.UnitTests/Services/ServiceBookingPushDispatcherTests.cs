using FirebaseAdmin.Messaging;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;
using TripMate.Infrastructure.Services;

namespace TripMate.Infrastructure.UnitTests.Services;

public sealed class ServiceBookingPushDispatcherTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Active_traveler_owner_receives_a_generic_lock_screen_push_and_provider_notices_are_skipped()
    {
        await using var db = CreateContext();
        var traveler = new User { FullName = "Nguyen Van A", Email = "a@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active };
        var provider = new User { FullName = "Owner B", Email = "b@example.test", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
        db.Users.AddRange(traveler, provider);
        await db.SaveChangesAsync();

        var booking = ServiceBooking.CreatePendingRequest(traveler.Id, 9, Now.AddDays(2), Now.AddDays(3), 1, 500_000m, Now);
        db.ServiceBookings.Add(booking);
        await db.SaveChangesAsync();

        db.PushDeviceTokens.AddRange(
            PushDeviceToken.Register(traveler, Guid.NewGuid(), "enc:tok-traveler", new string('a', 64), Now),
            PushDeviceToken.Register(provider, Guid.NewGuid(), "enc:tok-provider", new string('b', 64), Now));

        var before = DateTime.UtcNow;
        var travelerNotice = new TripMate.Domain.Entities.Notification
        {
            UserId = traveler.Id,
            Channel = NotificationChannel.InApp,
            Type = ProviderRequestEvents.NotificationType,
            Title = "Thanh toán 500.000 VND · SR-1",
            Body = "SĐT 0905123456 · Hoàn 500.000 VND",
            RelatedEntityType = ProviderRequestEvents.EntityType,
            RelatedEntityId = booking.Id,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = Now,
        };
        var providerNotice = new TripMate.Domain.Entities.Notification
        {
            UserId = provider.Id,
            Channel = NotificationChannel.InApp,
            Type = ProviderRequestEvents.NotificationType,
            Title = "Provider notice",
            Body = "Provider body",
            RelatedEntityType = ProviderRequestEvents.EntityType,
            RelatedEntityId = booking.Id,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = Now,
        };
        db.Notifications.AddRange(travelerNotice, providerNotice);
        await db.SaveChangesAsync();

        var transport = new RecordingTransport();
        var dispatcher = new ServiceBookingPushDispatcher(
            db,
            new PrefixProtector(),
            transport,
            new FixedClock(Now),
            NullLogger<ServiceBookingPushDispatcher>.Instance);

        await dispatcher.DeliverAsync(travelerNotice.Id, CancellationToken.None);
        await dispatcher.DeliverAsync(providerNotice.Id, CancellationToken.None);

        transport.Messages.Should().HaveCount(1);
        var sent = transport.Messages.Single();
        sent.Tokens.Should().Equal("tok-traveler");
        sent.Notification.Title.Should().Be(ServiceBookingPushDispatcher.GenericTitle);
        sent.Notification.Body.Should().Be(ServiceBookingPushDispatcher.GenericBody);
        sent.Notification.Title.Should().NotContain("500.000").And.NotContain("0905123456");
        sent.Notification.Body.Should().NotContain("500.000").And.NotContain("0905123456");
        sent.Data["kind"].Should().Be("ServiceBooking");
        sent.Data["bookingId"].Should().Be(booking.Id.ToString());
        sent.Data["notificationId"].Should().Be(travelerNotice.Id.ToString());
        sent.Android.Priority.Should().Be(Priority.High);
        sent.Android.Notification.Visibility.Should().Be(NotificationVisibility.PRIVATE);
        sent.Android.Notification.EventTimestamp.Should().BeOnOrAfter(before);
    }

    [Fact]
    public async Task Corrupted_and_unregistered_tokens_are_deactivated_and_transport_errors_do_not_throw()
    {
        await using var db = CreateContext();
        var traveler = new User { FullName = "Guest", Email = "g@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active };
        db.Users.Add(traveler);
        await db.SaveChangesAsync();

        var booking = ServiceBooking.CreatePendingRequest(traveler.Id, 9, Now.AddDays(2), Now.AddDays(3), 1, 200_000m, Now);
        db.ServiceBookings.Add(booking);
        await db.SaveChangesAsync();

        var bad = PushDeviceToken.Register(traveler, Guid.NewGuid(), "corrupt", new string('c', 64), Now);
        var stale = PushDeviceToken.Register(traveler, Guid.NewGuid(), "enc:stale-tok", new string('d', 64), Now);
        var healthy = PushDeviceToken.Register(traveler, Guid.NewGuid(), "enc:good-tok", new string('e', 64), Now);
        db.PushDeviceTokens.AddRange(bad, stale, healthy);

        var notice = new TripMate.Domain.Entities.Notification
        {
            UserId = traveler.Id,
            Channel = NotificationChannel.InApp,
            Type = ProviderRequestEvents.NotificationType,
            Title = "Update",
            Body = "Body",
            RelatedEntityType = ProviderRequestEvents.EntityType,
            RelatedEntityId = booking.Id,
            Status = NotificationStatus.Pending,
            CreatedAtUtc = Now,
        };
        db.Notifications.Add(notice);
        await db.SaveChangesAsync();

        var transport = new RecordingTransport { InvalidProtectedTokens = ["enc:stale-tok"] };
        var dispatcher = new ServiceBookingPushDispatcher(
            db,
            new PrefixProtector(),
            transport,
            new FixedClock(Now.AddMinutes(1)),
            NullLogger<ServiceBookingPushDispatcher>.Instance);

        await dispatcher.DeliverAsync(notice.Id, CancellationToken.None);

        var tokens = await db.PushDeviceTokens.AsNoTracking().ToListAsync();
        tokens.Single(t => t.ProtectedToken == "corrupt").DeactivatedAtUtc.Should().NotBeNull();
        tokens.Single(t => t.ProtectedToken == "enc:stale-tok").DeactivatedAtUtc.Should().NotBeNull();
        tokens.Single(t => t.ProtectedToken == "enc:good-tok").DeactivatedAtUtc.Should().BeNull();

        var failing = new ServiceBookingPushDispatcher(
            db,
            new PrefixProtector(),
            new ThrowingTransport(),
            new FixedClock(Now.AddMinutes(2)),
            NullLogger<ServiceBookingPushDispatcher>.Instance);
        var act = () => failing.DeliverAsync(notice.Id, CancellationToken.None);
        await act.Should().NotThrowAsync();
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"service-booking-push-{Guid.NewGuid():N}")
            .Options;
        return new ApplicationDbContext(options);
    }

    private sealed class PrefixProtector : IPushTokenProtector
    {
        public string Protect(string plainToken) => "enc:" + plainToken;

        public string Unprotect(string protectedToken) =>
            protectedToken.StartsWith("enc:", StringComparison.Ordinal)
                ? protectedToken[4..]
                : throw new InvalidOperationException("Corrupted token.");
    }

    private sealed class FixedClock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class RecordingTransport : IServiceBookingPushTransport
    {
        public List<MulticastMessage> Messages { get; } = [];
        public IReadOnlyCollection<string> InvalidProtectedTokens { get; init; } = [];

        public Task<IReadOnlyCollection<string>> SendAsync(
            IReadOnlyList<(string ProtectedToken, string PlainToken)> devices,
            MulticastMessage message,
            CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return Task.FromResult(InvalidProtectedTokens);
        }
    }

    private sealed class ThrowingTransport : IServiceBookingPushTransport
    {
        public Task<IReadOnlyCollection<string>> SendAsync(
            IReadOnlyList<(string ProtectedToken, string PlainToken)> devices,
            MulticastMessage message,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated FCM outage");
    }
}