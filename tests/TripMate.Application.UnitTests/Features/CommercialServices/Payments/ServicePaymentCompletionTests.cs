using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Payments;

/// <summary>TM-231 plan C4: the completion shared by the webhook, mock-complete and sync (spec §12.3 C6–C12).</summary>
public sealed class ServicePaymentCompletionTests
{
    private const long ProviderUserId = 30;
    private const long TravelerUserId = 10;
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-12-09T01:00:00Z");
    private static readonly DateTimeOffset Accepted = Submitted.AddHours(1);
    private static readonly DateTimeOffset Deadline = Accepted.AddHours(24);
    private static readonly DateTimeOffset Day = Submitted.AddDays(5);

    [Fact]
    public async Task PaidInTime_ConfirmsTheBooking_AndNotifiesBothParties()
    {
        await using var fixture = await Fixture.Create();
        var (bookingId, attempt) = await fixture.AwaitingPaymentAsync();

        var result = await fixture.CompleteAsync(Paid(attempt, Accepted.AddHours(2)), now: Accepted.AddHours(2));

        result.Status.Should().Be(ServicePaymentCompletionStatus.Applied);
        result.Outcome.Should().Be(ServicePaymentOutcome.Confirmed);
        result.ServiceBookingId.Should().Be(bookingId);
        var booking = await fixture.BookingAsync(bookingId);
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusPaid);
        booking.AmountPaid.Should().Be(attempt.AmountVnd);
        (await fixture.AttemptAsync(attempt.Id)).Status.Should().Be(ServicePaymentAttempt.Success);
        var notices = await fixture.NotificationsAsync();
        notices.Select(notice => notice.UserId).Should().BeEquivalentTo([TravelerUserId, ProviderUserId]);
        notices.Should().OnlyContain(notice => notice.RelatedEntityId == bookingId);
        notices.Single(notice => notice.UserId == ProviderUserId).Body.Should().Contain("200.000 VND");
        (await fixture.Database.AuditLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task AReplayedPayment_ChangesNothing_AndSendsNoSecondNotice()
    {
        await using var fixture = await Fixture.Create();
        var (_, attempt) = await fixture.AwaitingPaymentAsync();
        await fixture.CompleteAsync(Paid(attempt, Accepted.AddHours(2)), Accepted.AddHours(2));

        var replay = await fixture.CompleteAsync(Paid(attempt, Accepted.AddHours(2)), Accepted.AddHours(3));

        replay.Status.Should().Be(ServicePaymentCompletionStatus.Replayed);
        (await fixture.NotificationsAsync()).Should().HaveCount(2);
        (await fixture.Database.AuditLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task AnUnknownOrderCode_IsReported_WithoutAnyChange()
    {
        await using var fixture = await Fixture.Create();
        var (bookingId, attempt) = await fixture.AwaitingPaymentAsync();

        var result = await fixture.CompleteAsync(
            Paid(attempt, Accepted.AddHours(2)) with { OrderCode = attempt.OrderCode + 1 }, Accepted.AddHours(2));

        result.Status.Should().Be(ServicePaymentCompletionStatus.UnknownOrder);
        (await fixture.BookingAsync(bookingId)).Status.Should().Be(ServiceBooking.AwaitingPayment);
    }

    public static TheoryData<string> Mismatches => ["amount", "link", "creating"];

    [Theory]
    [MemberData(nameof(Mismatches))]
    public async Task APaymentThatDoesNotMatchTheAttempt_IsRejected_WithoutAnyChange(string mismatch)
    {
        await using var fixture = await Fixture.Create();
        var (bookingId, attempt) = await fixture.AwaitingPaymentAsync(attachLink: mismatch != "creating");
        var payment = mismatch switch
        {
            "amount" => Paid(attempt, Accepted.AddHours(2)) with { AmountVnd = attempt.AmountVnd - 1 },
            "link" => Paid(attempt, Accepted.AddHours(2)) with { PaymentLinkId = "someone-else" },
            _ => Paid(attempt, Accepted.AddHours(2)) with { PaymentLinkId = "link-unknown" },
        };

        var result = await fixture.CompleteAsync(payment, Accepted.AddHours(2));

        result.Status.Should().Be(ServicePaymentCompletionStatus.Mismatch);
        (await fixture.BookingAsync(bookingId)).Status.Should().Be(ServiceBooking.AwaitingPayment);
        (await fixture.AttemptAsync(attempt.Id)).Status.Should().NotBe(ServicePaymentAttempt.Success);
        (await fixture.NotificationsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ADifferentReferenceForAnAlreadyPaidOrder_IsRejected()
    {
        await using var fixture = await Fixture.Create();
        var (_, attempt) = await fixture.AwaitingPaymentAsync();
        await fixture.CompleteAsync(Paid(attempt, Accepted.AddHours(2)), Accepted.AddHours(2));

        var result = await fixture.CompleteAsync(
            Paid(attempt, Accepted.AddHours(2)) with { GatewayReference = "other-ref" }, Accepted.AddHours(3));

        result.Status.Should().Be(ServicePaymentCompletionStatus.Mismatch);
        (await fixture.NotificationsAsync()).Should().HaveCount(2);
    }

    [Fact]
    public async Task Vehicle_payment_recovery_refunds_when_a_later_pickup_now_overlaps()
    {
        await using var fixture = await Fixture.Create(slots: 1);
        var (bookingId, attempt) = await fixture.AwaitingPaymentAsync(endsAt: Day.AddHours(8));
        await fixture.ExpireAsync(bookingId);
        fixture.Database.ServiceAvailability.Add(new ServiceAvailability(fixture.ServiceId, Day.AddHours(6), 1));
        await fixture.AddConfirmedBookingAsync(11, Day.AddHours(6));

        var result = await fixture.CompleteAsync(Paid(attempt, Deadline.AddSeconds(-30)), Deadline.AddMinutes(5));

        result.Outcome.Should().Be(ServicePaymentOutcome.RefundPending);
        (await fixture.BookingAsync(bookingId)).Status.Should().Be(ServiceBooking.Cancelled);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public async Task In_time_payment_first_seen_at_or_after_the_end_is_refunded_once(bool expired, int minutesAfter)
    {
        await using var fixture = await Fixture.Create(slots: 1);
        var end = Day.AddHours(8);
        var (bookingId, attempt) = await fixture.AwaitingPaymentAsync(endsAt: end);
        if (expired) await fixture.ExpireAsync(bookingId);
        var paid = Paid(attempt, Deadline.AddSeconds(-30));
        var arrived = end.AddMinutes(minutesAfter);

        var result = await fixture.CompleteAsync(paid, arrived);
        result.Outcome.Should().Be(ServicePaymentOutcome.RefundPending);
        (await fixture.CompleteAsync(paid, arrived.AddMinutes(1))).Status.Should().Be(ServicePaymentCompletionStatus.Replayed);
        var booking = await fixture.BookingAsync(bookingId);
        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.RefundAmount.Should().Be(attempt.AmountVnd);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
    }

    [Fact]
    public async Task PaidInTime_AfterTheExpiryJob_WithTheUnitStillFree_IsReinstated()
    {
        await using var fixture = await Fixture.Create(slots: 1);
        var (bookingId, attempt) = await fixture.AwaitingPaymentAsync();
        await fixture.ExpireAsync(bookingId);

        var result = await fixture.CompleteAsync(Paid(attempt, Deadline.AddSeconds(-30)), Deadline.AddMinutes(5));

        result.Outcome.Should().Be(ServicePaymentOutcome.Reinstated);
        (await fixture.BookingAsync(bookingId)).Status.Should().Be(ServiceBooking.Confirmed);
        fixture.Lock.Verify(locks => locks.AcquireAvailabilityAsync(fixture.ServiceId, Day, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task PaidInTime_AfterTheExpiryJob_WithTheUnitTaken_IsCancelledForRefund()
    {
        await using var fixture = await Fixture.Create(slots: 1);
        var (bookingId, attempt) = await fixture.AwaitingPaymentAsync();
        await fixture.ExpireAsync(bookingId);
        await fixture.AddConfirmedBookingAsync(travelerId: 11);

        var result = await fixture.CompleteAsync(Paid(attempt, Deadline.AddSeconds(-30)), Deadline.AddMinutes(5));

        result.Outcome.Should().Be(ServicePaymentOutcome.RefundPending);
        var booking = await fixture.BookingAsync(bookingId);
        booking.Status.Should().Be(ServiceBooking.Cancelled);
        booking.CancelledBy.Should().Be(ServiceBooking.CancelledBySystem);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        booking.RefundAmount.Should().Be(attempt.AmountVnd);
        var providerNotice = (await fixture.NotificationsAsync()).Single(notice => notice.UserId == ProviderUserId);
        providerNotice.Body.Should().Contain("hoàn");
    }

    [Fact]
    public async Task ASecondLinkPaidForAnAlreadyPaidBooking_IsRecordedForRefund()
    {
        await using var fixture = await Fixture.Create();
        var (bookingId, first) = await fixture.AwaitingPaymentAsync();
        await fixture.CompleteAsync(Paid(first, Accepted.AddHours(2)), Accepted.AddHours(2));
        var second = await fixture.AddClosedAttemptAsync(bookingId);

        var result = await fixture.CompleteAsync(Paid(second, Accepted.AddHours(3)), Accepted.AddHours(3));

        result.Outcome.Should().Be(ServicePaymentOutcome.DuplicateRefund);
        var booking = await fixture.BookingAsync(bookingId);
        booking.Status.Should().Be(ServiceBooking.Confirmed);
        booking.RefundAmount.Should().Be(second.AmountVnd);
        (await fixture.AttemptAsync(second.Id)).Status.Should().Be(ServicePaymentAttempt.Success);
    }

    private static VerifiedServicePayment Paid(ServicePaymentAttempt attempt, DateTimeOffset paidAt) =>
        new(attempt.OrderCode, attempt.AmountVnd, attempt.PaymentLinkId ?? "link-unknown", $"ref-{attempt.OrderCode}", paidAt);

    private sealed class Fixture : IAsyncDisposable
    {
        public ApplicationDbContext Database { get; } = new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Mock<IApplicationDbContext> Port { get; } = new();
        public Mock<IServiceProviderRequestLock> Lock { get; } = new();
        public long ServiceId { get; private set; }
        private long _channelId;

        public static async Task<Fixture> Create(int slots = 2)
        {
            var fixture = new Fixture();
            var db = fixture.Database;
            var providerUser = new User { Id = ProviderUserId, FullName = "Provider", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
            db.Users.AddRange(providerUser,
                new User { Id = TravelerUserId, FullName = "Traveler A", Email = "a@example.test", Status = AccountStatus.Active },
                new User { Id = 11, FullName = "Traveler B", Email = "b@example.test", Status = AccountStatus.Active });
            var provider = ServiceProvider.Create("Da Nang Ride", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
            provider.AssignAccount(providerUser);
            db.ServiceProviders.Add(provider);
            var vehicle = CommercialService.Create(provider, CommercialService.CategoryVehicle, "Honda Vision", 200_000m,
                CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Submitted);
            vehicle.SetPaymentPolicy(CommercialService.PaymentPolicyFull, null, Submitted);
            db.CommercialServices.Add(vehicle);
            var channel = OperatorPaymentChannel.Create(ProviderUserId, Submitted);
            channel.SetCredentialRefs("client-ref", "api-ref", "checksum-ref", "0123456789", "PARTNER", "970436", Submitted);
            channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Submitted);
            db.OperatorPaymentChannels.Add(channel);
            await db.SaveChangesAsync();
            db.ServiceAvailability.Add(new ServiceAvailability(vehicle.Id, Day, slots));
            await db.SaveChangesAsync();
            fixture.ServiceId = vehicle.Id;
            fixture._channelId = channel.Id;

            var port = fixture.Port;
            port.SetupGet(p => p.Users).Returns(db.Users);
            port.SetupGet(p => p.ServiceProviders).Returns(db.ServiceProviders);
            port.SetupGet(p => p.CommercialServices).Returns(db.CommercialServices);
            port.SetupGet(p => p.ServiceBookings).Returns(db.ServiceBookings);
            port.SetupGet(p => p.ServiceAvailability).Returns(db.ServiceAvailability);
            port.SetupGet(p => p.ServicePaymentAttempts).Returns(db.Set<ServicePaymentAttempt>());
            port.SetupGet(p => p.ProviderPoiLinks).Returns(db.Set<ProviderPoiLink>());
            port.SetupGet(p => p.AuditLogs).Returns(db.AuditLogs);
            port.SetupGet(p => p.Notifications).Returns(db.Notifications);
            port.Setup(p => p.SaveChangesAsync(It.IsAny<CancellationToken>()))
                .Returns((CancellationToken token) => db.SaveChangesAsync(token));
            port.Setup(p => p.ClearTrackedEntities()).Callback(() => db.ChangeTracker.Clear());
            port.Setup(p => p.ExecuteInTransactionAsync(
                    It.IsAny<Func<CancellationToken, Task<ServicePaymentCompletionResult>>>(), It.IsAny<CancellationToken>()))
                .Returns((Func<CancellationToken, Task<ServicePaymentCompletionResult>> action, CancellationToken token) => action(token));
            return fixture;
        }

        public async Task<(long BookingId, ServicePaymentAttempt Attempt)> AwaitingPaymentAsync(bool attachLink = true,
            DateTimeOffset? endsAt = null)
        {
            var booking = NewRequest(TravelerUserId, endsAt);
            booking.TryAccept(ProviderUserId, Accepted).Should().BeTrue();
            Database.ServiceBookings.Add(booking);
            await Database.SaveChangesAsync();
            var attempt = await AddAttemptAsync(booking.Id, booking.AmountDueOnline, attachLink, close: false);
            return (booking.Id, attempt);
        }

        public async Task<ServicePaymentAttempt> AddClosedAttemptAsync(long bookingId)
        {
            var booking = await Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == bookingId);
            return await AddAttemptAsync(bookingId, booking.AmountDueOnline, attachLink: true, close: true);
        }

        public async Task AddConfirmedBookingAsync(long travelerId, DateTimeOffset? start = null)
        {
            var other = ServiceBooking.CreatePendingRequest(travelerId, ServiceId, start ?? Day,
                start?.AddHours(4), 1, 200_000m, Submitted);
            other.SetSubmission(Guid.NewGuid(), new string('b', 64), "Other", "0905000000", "o@example.test");
            other.TryAccept(ProviderUserId, Accepted).Should().BeTrue();
            other.Status.Should().Be(ServiceBooking.Confirmed);
            Database.ServiceBookings.Add(other);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
        }

        public async Task ExpireAsync(long bookingId)
        {
            var booking = await Database.ServiceBookings.SingleAsync(item => item.Id == bookingId);
            booking.TryExpirePayment(Deadline).Should().BeTrue();
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
        }

        public Task<ServicePaymentCompletionResult> CompleteAsync(VerifiedServicePayment payment, DateTimeOffset now)
        {
            Database.ChangeTracker.Clear();
            var clock = new Mock<IDateTimeProvider>();
            clock.SetupGet(c => c.UtcNow).Returns(now);
            return new ServicePaymentCompletion(Port.Object, Lock.Object, clock.Object).CompleteAsync(payment, default);
        }

        public Task<ServiceBooking> BookingAsync(long id) =>
            Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == id);

        public Task<ServicePaymentAttempt> AttemptAsync(long id) =>
            Database.Set<ServicePaymentAttempt>().AsNoTracking().SingleAsync(item => item.Id == id);

        public Task<List<Notification>> NotificationsAsync() => Database.Notifications.AsNoTracking().ToListAsync();

        public ValueTask DisposeAsync() => Database.DisposeAsync();

        private ServiceBooking NewRequest(long travelerId, DateTimeOffset? endsAt)
        {
            var booking = ServiceBooking.CreatePendingRequest(travelerId, ServiceId, Day, endsAt, 1, 200_000m, Submitted,
                paymentPolicy: CommercialService.PaymentPolicyFull, depositPercent: null);
            booking.SetSubmission(Guid.NewGuid(), new string('a', 64), "Traveler", "0905123456", "t@example.test");
            return booking;
        }

        private async Task<ServicePaymentAttempt> AddAttemptAsync(long bookingId, decimal amount, bool attachLink, bool close)
        {
            var attempt = ServicePaymentAttempt.Create(bookingId, PaymentGateway.PayOS, (long)amount, _channelId, 1,
                "enc:checksum", Accepted, Accepted.AddMinutes(15));
            if (attachLink) attempt.AttachLink($"link-{attempt.OrderCode}", "https://pay.example", Accepted);
            if (close) attempt.Cancel(Accepted.AddMinutes(1));
            Database.Set<ServicePaymentAttempt>().Add(attempt);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
            return attempt;
        }
    }
}