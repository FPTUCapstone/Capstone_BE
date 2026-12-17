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

/// <summary>TM-231 plan D3 (spec SB-09, SB-10, §12.4 D3–D4): provider cancellation and refund confirmation.</summary>
public sealed class ProviderRequestCancelRefundTests
{
    private const long ProviderUserId = 30;
    private const long OtherProviderUserId = 31;
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-03T04:00:00Z");
    private static readonly DateTimeOffset Day1 = DateTimeOffset.Parse("2026-12-10T01:00:00Z");

    [Fact]
    public async Task Cancelling_a_paid_booking_refunds_everything_and_tells_the_traveler()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);

        var result = await fixture.CancelAsync(id, "Xe gặp sự cố, không thể phục vụ");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(ServiceBooking.Cancelled);
        result.Value.CancelledBy.Should().Be(ServiceBooking.CancelledByProvider);
        result.Value.CancellationReason.Should().Be("Xe gặp sự cố, không thể phục vụ");
        result.Value.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        result.Value.RefundAmount.Should().Be(1_000_000m);
        result.Value.AmountPaid.Should().Be(1_000_000m);
        var notice = await fixture.Database.Notifications.AsNoTracking().SingleAsync();
        notice.UserId.Should().Be(10);
        notice.Body.Should().Contain("Xe gặp sự cố").And.Contain("1.000.000 VND");
        var audit = await fixture.Database.AuditLogs.AsNoTracking().SingleAsync();
        audit.ActionType.Should().Be(ProviderRequestEvents.CancelActionType);
    }

    [Fact]
    public async Task Cancelling_while_awaiting_payment_closes_the_payment_link_and_frees_the_unit()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddAwaitingPaymentAsync(withOpenAttempt: true);

        var result = await fixture.CancelAsync(id, "Không còn xe");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.RefundStatus.Should().Be(ServiceBooking.RefundStatusNone);
        (await fixture.Database.ServicePaymentAttempts.AsNoTracking().SingleAsync()).Status
            .Should().Be(ServicePaymentAttempt.Expired);
        (await fixture.Database.ServiceBookings.AsNoTracking().Where(item => item.Status == ServiceBooking.AwaitingPayment)
            .CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("x", true)]
    [InlineData(1000, true)]
    [InlineData(1001, false)]
    public async Task Cancel_reason_boundaries(object? reason, bool accepted)
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        var text = reason is int length ? new string('x', length) : (string?)reason;

        var result = await fixture.CancelAsync(id, text);

        result.IsSuccess.Should().Be(accepted);
        if (!accepted) result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidInput);
    }

    [Fact]
    public async Task Another_provider_cannot_cancel_or_confirm_a_refund_of_this_booking()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        await fixture.CancelAsync(id, "lý do");

        fixture.ActAs(OtherProviderUserId);
        var cancel = await fixture.CancelAsync(id, "lý do khác");
        var refund = await fixture.ConfirmRefundAsync(id, "FT-1");

        cancel.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
        refund.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
    }

    [Fact]
    public async Task Cancelling_a_completed_booking_is_refused()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        await fixture.SetStatusAsync(id, ServiceBooking.Completed);

        var result = await fixture.CancelAsync(id, "lý do");

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
    }

    [Fact]
    public async Task Cancelling_with_a_stale_row_version_is_a_version_conflict()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);

        var result = await fixture.CancelAsync(id, "lý do", rowVersion: Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));

        result.ErrorCode.Should().Be(ProviderRequestErrors.VersionConflict);
    }

    [Fact]
    public async Task Replaying_a_cancel_with_the_same_key_returns_the_first_response_once()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        var key = Guid.NewGuid();

        var first = await fixture.CancelAsync(id, "lý do", key: key);
        var replay = await fixture.CancelAsync(id, "lý do", key: key);

        replay.IsSuccess.Should().BeTrue(replay.ErrorMessage);
        replay.Value.Should().Be(first.Value);
        fixture.Database.AuditLogs.Should().HaveCount(1);
        fixture.Database.Notifications.Should().HaveCount(1);
    }

    [Fact]
    public async Task Reusing_a_cancel_key_for_another_reason_is_an_idempotency_mismatch()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        var key = Guid.NewGuid();
        await fixture.CancelAsync(id, "lý do", key: key);

        var result = await fixture.CancelAsync(id, "lý do khác", key: key);

        result.ErrorCode.Should().Be(ProviderRequestErrors.IdempotencyMismatch);
    }

    [Fact]
    public async Task Refund_confirmation_reports_the_transfer_and_tells_the_traveler()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        await fixture.CancelAsync(id, "lý do");
        fixture.Database.Notifications.RemoveRange(fixture.Database.Notifications);
        fixture.Database.AuditLogs.RemoveRange(fixture.Database.AuditLogs);
        await fixture.Database.SaveChangesAsync();

        var result = await fixture.ConfirmRefundAsync(id, "  FT2612090001  ");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        result.Value.RefundReported.Should().BePositive();
        result.Value.RefundReference.Should().Be("FT2612090001");
        var notice = await fixture.Database.Notifications.AsNoTracking().SingleAsync();
        notice.UserId.Should().Be(10);
        notice.Body.Should().Contain("FT2612090001");
        (await fixture.Database.AuditLogs.AsNoTracking().SingleAsync()).ActionType
            .Should().Be(ProviderRequestEvents.RefundActionType);
    }

    [Fact]
    public async Task Refund_confirmation_with_the_same_reference_and_a_new_key_is_a_quiet_success()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        await fixture.CancelAsync(id, "lý do");
        await fixture.ConfirmRefundAsync(id, "FT-1");
        var audits = await fixture.Database.AuditLogs.CountAsync();
        var notices = await fixture.Database.Notifications.CountAsync();

        var replay = await fixture.ConfirmRefundAsync(id, "FT-1");

        replay.IsSuccess.Should().BeTrue(replay.ErrorMessage);
        (await fixture.Database.AuditLogs.CountAsync()).Should().Be(audits);
        (await fixture.Database.Notifications.CountAsync()).Should().Be(notices);
    }

    [Fact]
    public async Task Refund_confirmation_with_another_reference_after_completion_is_refused()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        await fixture.CancelAsync(id, "lý do");
        await fixture.ConfirmRefundAsync(id, "FT-1");

        var result = await fixture.ConfirmRefundAsync(id, "FT-2");

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.RefundNotPending);
    }

    [Fact]
    public async Task Refund_confirmation_needs_a_pending_refund()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);

        var result = await fixture.ConfirmRefundAsync(id, "FT-1");

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.RefundNotPending);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("  ", false)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public async Task Refund_reference_boundaries(object? reference, bool accepted)
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        await fixture.CancelAsync(id, "lý do");
        var text = reference is int length ? new string('r', length) : (string?)reference;

        var result = await fixture.ConfirmRefundAsync(id, text);

        result.IsSuccess.Should().Be(accepted);
        if (!accepted) result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidInput);
    }

    [Fact]
    public async Task A_duplicate_payment_refund_can_be_confirmed_while_the_booking_stays_confirmed()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        await fixture.AddDuplicatePaymentAsync(id, 1_000_000m);

        var result = await fixture.ConfirmRefundAsync(id, "FT-DUP");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(ServiceBooking.Confirmed);
        result.Value.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
        result.Value.RefundReported.Should().BePositive();
    }

    [Fact]
    public async Task The_provider_detail_shows_payment_cancellation_and_refund_state()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        await fixture.CancelAsync(id, "lý do");

        var detail = await new GetServiceProviderRequestHandler(fixture.Port.Object, fixture.Current.Object)
            .Handle(new GetServiceProviderRequest(id), default);

        detail.IsSuccess.Should().BeTrue(detail.ErrorMessage);
        detail.Value.PaymentPolicy.Should().Be(CommercialService.PaymentPolicyFull);
        detail.Value.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusPaid);
        detail.Value.AmountPaid.Should().Be(1_000_000m);
        detail.Value.CancelledBy.Should().Be(ServiceBooking.CancelledByProvider);
        detail.Value.RefundAmount.Should().Be(1_000_000m);
        detail.Value.RefundStatus.Should().Be(ServiceBooking.RefundStatusPending);
    }

    [Fact]
    public async Task The_provider_list_can_filter_awaiting_payment()
    {
        await using var fixture = await Fixture.Create();
        await fixture.AddAwaitingPaymentAsync(withOpenAttempt: false);

        var page = await new ListServiceProviderRequestsHandler(fixture.Port.Object, fixture.Current.Object)
            .Handle(new ListServiceProviderRequests(ServiceBooking.AwaitingPayment), default);

        page.IsSuccess.Should().BeTrue(page.ErrorMessage);
        page.Value.Items.Should().ContainSingle();
    }

    [Fact]
    public async Task Traveler_can_only_review_their_own_current_transfer()
    {
        await using var fixture = await Fixture.Create();
        var id = await fixture.AddPaidAsync(1_000_000m);
        await fixture.CancelAsync(id, "Xe hỏng");
        await fixture.ConfirmRefundAsync(id, "FT-1");
        var db = fixture.Database;
        db.ChangeTracker.Clear();
        var booking = await db.ServiceBookings.SingleAsync(b => b.Id == id);
        db.Users.Add(new User { Id = 11, Role = UserRole.Traveler, FullName = "Other traveler", Status = AccountStatus.Active });
        (await db.Users.SingleAsync(u => u.Id == 10)).Role = UserRole.Traveler;
        await db.SaveChangesAsync();
        fixture.Current.SetupGet(c => c.Role).Returns(nameof(UserRole.Traveler));
        fixture.Current.SetupGet(c => c.UserId).Returns(11L);
        var handler = new ReviewServiceRefundHandler(fixture.Port.Object, fixture.Current.Object, fixture.Clock.Object);
        var request = new ReviewServiceRefund(id, "received", Convert.ToBase64String(booking.RowVersion), null);
        (await handler.Handle(request, default)).ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
        fixture.Current.SetupGet(c => c.UserId).Returns(10L);
        (await handler.Handle(request with { Decision = "verified" }, default)).ErrorCode.Should().Be(ProviderRequestErrors.Forbidden);
        (await handler.Handle(request with { Version = "old" }, default)).ErrorCode.Should().Be(ProviderRequestErrors.VersionConflict);
        (await handler.Handle(request, default)).IsSuccess.Should().BeTrue();
        booking.RefundSettled.Should().Be(1_000_000m);
        booking.RefundStatus.Should().Be(ServiceBooking.RefundStatusCompleted);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private long _channelId;

        public ApplicationDbContext Database { get; } = new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Mock<IApplicationDbContext> Port { get; } = new();
        public Mock<ICurrentUserService> Current { get; } = new();
        public Mock<IDateTimeProvider> Clock { get; } = new();
        public Mock<IServiceProviderRequestLock> Lock { get; } = new();
        private CommercialService Vehicle { get; set; } = null!;

        public static async Task<Fixture> Create()
        {
            var fixture = new Fixture();
            var db = fixture.Database;
            var providerUser = new User { Id = ProviderUserId, FullName = "Provider", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
            var otherUser = new User { Id = OtherProviderUserId, FullName = "Other", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
            db.Users.AddRange(providerUser, otherUser,
                new User { Id = 10, FullName = "Traveler A", Email = "a@example.test", Status = AccountStatus.Active });
            var provider = ServiceProvider.Create("Da Nang Ride", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
            provider.AssignAccount(providerUser);
            var other = ServiceProvider.Create("Other Ride", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
            other.AssignAccount(otherUser);
            db.ServiceProviders.AddRange(provider, other);
            fixture.Vehicle = CommercialService.Create(provider, CommercialService.CategoryVehicle, "Honda Vision",
                1_000_000m, CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true,
                null, null, null, Now);
            fixture.Vehicle.SetPaymentPolicy(CommercialService.PaymentPolicyFull, null, Now);
            db.CommercialServices.Add(fixture.Vehicle);
            var channel = OperatorPaymentChannel.Create(ProviderUserId, Now);
            channel.SetCredentialRefs("client-ref", "api-ref", "checksum-ref", "0123456789", "PARTNER", "970436", Now);
            channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Now);
            db.OperatorPaymentChannels.Add(channel);
            await db.SaveChangesAsync();
            fixture._channelId = channel.Id;
            db.ServiceAvailability.Add(new ServiceAvailability(fixture.Vehicle.Id, Day1, 3));
            await db.SaveChangesAsync();

            fixture.ActAs(ProviderUserId);
            fixture.Clock.SetupGet(clock => clock.UtcNow).Returns(Now);
            fixture.Port.SetupGet(port => port.Users).Returns(db.Users);
            fixture.Port.SetupGet(port => port.ServiceProviders).Returns(db.ServiceProviders);
            fixture.Port.SetupGet(port => port.CommercialServices).Returns(db.CommercialServices);
            fixture.Port.SetupGet(port => port.ServiceBookings).Returns(db.ServiceBookings);
            fixture.Port.SetupGet(port => port.ServiceAvailability).Returns(db.ServiceAvailability);
            fixture.Port.SetupGet(port => port.OperatorPaymentChannels).Returns(db.OperatorPaymentChannels);
            fixture.Port.SetupGet(port => port.ProviderPoiLinks).Returns(db.Set<ProviderPoiLink>());
            fixture.Port.SetupGet(port => port.ServicePaymentAttempts).Returns(db.ServicePaymentAttempts);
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

        public void ActAs(long userId)
        {
            Current.SetupGet(current => current.UserId).Returns(userId);
            Current.SetupGet(current => current.Role).Returns(nameof(UserRole.ServiceProvider));
        }

        /// <summary>A prepaid request accepted by the provider (AwaitingPayment, deadline Now + 24h).</summary>
        public async Task<long> AddAwaitingPaymentAsync(bool withOpenAttempt)
        {
            var booking = ServiceBooking.CreatePendingRequest(10, Vehicle.Id, Day1, null, 1, 1_000_000m, Now,
                paymentPolicy: CommercialService.PaymentPolicyFull);
            booking.SetSubmission(Guid.NewGuid(), new string('a', 64), "Traveler", "0905123456", "t@example.test");
            booking.TryAccept(ProviderUserId, Now).Should().BeTrue();
            Database.ServiceBookings.Add(booking);
            await Database.SaveChangesAsync();
            typeof(ServiceBooking).GetProperty(nameof(ServiceBooking.RowVersion))!.SetValue(booking, new byte[8]);
            await Database.SaveChangesAsync();
            if (withOpenAttempt)
            {
                var attempt = ServicePaymentAttempt.Create(booking.Id, PaymentGateway.PayOS, 1_000_000, _channelId, 1,
                    "checksum-ref", Now, Now.AddMinutes(15));
                attempt.AttachLink("link-1", "https://pay.example.test/1", Now);
                Database.ServicePaymentAttempts.Add(attempt);
                await Database.SaveChangesAsync();
            }

            Database.ChangeTracker.Clear();
            return booking.Id;
        }

        public async Task<long> AddPaidAsync(decimal total)
        {
            var id = await AddAwaitingPaymentAsync(withOpenAttempt: false);
            var booking = await Database.ServiceBookings.SingleAsync(item => item.Id == id);
            booking.ApplyVerifiedPayment(total, Now.AddHours(1), false, Now.AddHours(1))
                .Should().Be(ServicePaymentOutcome.Confirmed);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
            return id;
        }

        public async Task AddDuplicatePaymentAsync(long id, decimal amount)
        {
            var booking = await Database.ServiceBookings.SingleAsync(item => item.Id == id);
            booking.ApplyVerifiedPayment(amount, Now.AddHours(2), false, Now.AddHours(2))
                .Should().Be(ServicePaymentOutcome.DuplicateRefund);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
        }

        public async Task SetStatusAsync(long id, string status)
        {
            var booking = await Database.ServiceBookings.SingleAsync(item => item.Id == id);
            typeof(ServiceBooking).GetProperty(nameof(ServiceBooking.Status))!.SetValue(booking, status);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
        }

        public async Task<Result<ProviderRequestDetail>> CancelAsync(long id, string? reason, Guid? key = null,
            string? rowVersion = null)
        {
            Database.ChangeTracker.Clear();
            var version = rowVersion ?? await VersionAsync(id);
            return await new CancelServiceProviderRequestHandler(Port.Object, Current.Object,
                new ProviderRequestMutationService(Port.Object, Lock.Object, Clock.Object))
                .Handle(new CancelServiceProviderRequest(id, reason, version, key ?? Guid.NewGuid()), default);
        }

        public async Task<Result<ProviderRequestDetail>> ConfirmRefundAsync(long id, string? reference)
        {
            Database.ChangeTracker.Clear();
            return await new ConfirmServiceRefundHandler(Port.Object, Current.Object,
                new ProviderRequestMutationService(Port.Object, Lock.Object, Clock.Object))
                .Handle(new ConfirmServiceRefund(id, reference, await VersionAsync(id), Guid.NewGuid()), default);
        }

        private async Task<string> VersionAsync(long id) =>
            Convert.ToBase64String((await Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == id)).RowVersion);

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
