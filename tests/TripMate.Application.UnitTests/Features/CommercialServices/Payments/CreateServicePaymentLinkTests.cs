using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Payments;

/// <summary>TM-231 plan C3: create or reuse the payOS link of an accepted prepaid request (spec §12.3 C1–C4, C14).</summary>
public sealed class CreateServicePaymentLinkTests
{
    private const long TravelerId = 10;
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-12-09T01:00:00Z");
    private static readonly DateTimeOffset Accepted = Submitted.AddHours(1);
    private static readonly DateTimeOffset Deadline = Accepted.AddHours(24);
    private static readonly DateTimeOffset Day = Submitted.AddDays(5);

    [Fact]
    public async Task Traveler_GetsALinkForTheAmountDue_IntoTheProvidersChannel()
    {
        await using var fixture = await Fixture.Create();

        var result = await fixture.CreateAsync(Accepted.AddMinutes(5));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var attempt = await fixture.SingleAttemptAsync();
        attempt.Status.Should().Be(ServicePaymentAttempt.Pending);
        attempt.AmountVnd.Should().Be(200_000);
        attempt.ChannelId.Should().Be(fixture.ChannelId);
        attempt.ChecksumKeyRef.Should().Be("ref:checksum-key");
        attempt.ExpiresAtUtc.Should().Be(Accepted.AddMinutes(20));
        result.Value.CheckoutUrl.Should().Be($"https://pay.example/{attempt.OrderCode}");
        result.Value.OrderCode.Should().Be(attempt.OrderCode);
        result.Value.AmountVnd.Should().Be(200_000);
        result.Value.ExpiresAt.Should().Be(Accepted.AddMinutes(20));
        result.Value.PaymentDeadline.Should().Be(Deadline);
        var request = fixture.Gateway.Created.Single();
        request.Amount.Should().Be(200_000);
        request.OrderCode.Should().Be(attempt.OrderCode);
        request.Description.Should().Be($"TM SB{fixture.BookingId}");
        request.Description.Length.Should().BeLessThanOrEqualTo(25);
        fixture.Factory.Snapshots.Single().ChecksumKey.Should().Be("checksum-key");
    }

    [Fact]
    public async Task TheLinkNeverOutlivesThePaymentDeadline()
    {
        await using var fixture = await Fixture.Create();

        var result = await fixture.CreateAsync(Deadline.AddMinutes(-5));

        result.Value.ExpiresAt.Should().Be(Deadline);
    }

    [Fact]
    public async Task AValidLink_IsReused_WithoutCallingTheGatewayAgain()
    {
        await using var fixture = await Fixture.Create();
        var first = await fixture.CreateAsync(Accepted.AddMinutes(5));

        var second = await fixture.CreateAsync(Accepted.AddMinutes(19));

        second.Value.CheckoutUrl.Should().Be(first.Value.CheckoutUrl);
        fixture.Gateway.Created.Should().HaveCount(1);
    }

    [Fact]
    public async Task AnExpiredLink_IsCancelledRemotely_AndReplaced()
    {
        await using var fixture = await Fixture.Create();
        var first = await fixture.CreateAsync(Accepted.AddMinutes(5));

        var second = await fixture.CreateAsync(Accepted.AddMinutes(20));

        second.Value.OrderCode.Should().NotBe(first.Value.OrderCode);
        fixture.Gateway.Cancelled.Should().ContainSingle(cancel => cancel.OrderCode == first.Value.OrderCode);
        var attempts = await fixture.AttemptsAsync();
        attempts.Single(a => a.OrderCode == first.Value.OrderCode).Status.Should().Be(ServicePaymentAttempt.Expired);
        attempts.Single(a => a.OrderCode == second.Value.OrderCode).Status.Should().Be(ServicePaymentAttempt.Pending);
    }

    [Fact]
    public async Task AGatewayFailure_LeavesTheAttemptCreating_AndANewCallWaitsWhileItMayStillBeInFlight()
    {
        await using var fixture = await Fixture.Create();
        fixture.Gateway.FailNextCreate = true;

        var failed = await fixture.CreateAsync(Accepted.AddMinutes(5));
        var tooSoon = await fixture.CreateAsync(Accepted.AddMinutes(5).AddSeconds(30));

        failed.ErrorCode.Should().Be(CommercialServiceErrorCodes.PaymentGatewayUnavailable);
        (await fixture.SingleAttemptAsync()).Status.Should().Be(ServicePaymentAttempt.Creating);
        tooSoon.ErrorCode.Should().Be(CommercialServiceErrorCodes.PaymentLinkInProgress);
        fixture.Gateway.Created.Should().HaveCount(1);
    }

    [Fact]
    public async Task AStaleCreatingAttempt_IsReconciledBeforeANewOrder()
    {
        // C3: cancel the possibly-created remote order first, so one booking never has two live remote orders.
        await using var fixture = await Fixture.Create();
        fixture.Gateway.FailNextCreate = true;
        await fixture.CreateAsync(Accepted.AddMinutes(5));
        var stale = await fixture.SingleAttemptAsync();

        var retried = await fixture.CreateAsync(Accepted.AddMinutes(5) + ServicePaymentLinks.CreatingReconcileAfter);

        retried.IsSuccess.Should().BeTrue(retried.ErrorMessage);
        fixture.Gateway.Cancelled.Should().ContainSingle(cancel => cancel.OrderCode == stale.OrderCode);
        (await fixture.AttemptsAsync()).Single(a => a.Id == stale.Id).Status.Should().Be(ServicePaymentAttempt.Cancelled);
    }

    [Fact]
    public async Task AFailedRemoteCancel_DoesNotBlockTheReplacement()
    {
        // A closed attempt can still be paid remotely; the completion records that money (C9–C11).
        await using var fixture = await Fixture.Create();
        await fixture.CreateAsync(Accepted.AddMinutes(5));
        fixture.Gateway.FailCancel = true;

        var second = await fixture.CreateAsync(Accepted.AddMinutes(21));

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
    }

    [Fact]
    public async Task AnotherTraveler_DoesNotFindTheBooking()
    {
        await using var fixture = await Fixture.Create();

        var result = await fixture.CreateAsync(Accepted.AddMinutes(5), travelerId: 11);

        result.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
        fixture.Gateway.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task ANonTraveler_IsForbidden()
    {
        await using var fixture = await Fixture.Create();

        var result = await fixture.CreateAsync(Accepted.AddMinutes(5), role: nameof(UserRole.ServiceProvider));

        result.ErrorCode.Should().Be(ProviderRequestErrors.Forbidden);
    }

    [Fact]
    public async Task ABookingNotAwaitingPayment_IsInvalidState()
    {
        await using var fixture = await Fixture.Create();
        await fixture.ExpireBookingAsync();

        var result = await fixture.CreateAsync(Deadline.AddMinutes(1));

        result.ErrorCode.Should().Be(ProviderRequestErrors.InvalidState);
    }

    [Fact]
    public async Task AtTheDeadline_ThePaymentWindowIsClosed()
    {
        await using var fixture = await Fixture.Create();

        var result = await fixture.CreateAsync(Deadline);

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.PaymentWindowClosed);
        fixture.Gateway.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task AChannelThatIsNoLongerReady_BlocksTheLink()
    {
        await using var fixture = await Fixture.Create();
        await fixture.DisableChannelAsync();

        var result = await fixture.CreateAsync(Accepted.AddMinutes(5));

        result.ErrorCode.Should().Be(CommercialServiceErrorCodes.ChannelNotReady);
        (await fixture.AttemptsAsync()).Should().BeEmpty();
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private TestDbContext Database { get; } = TestDbContext.Create();
        public RecordingGateway Gateway { get; } = new();
        public RecordingFactory Factory { get; private set; } = null!;
        public long BookingId { get; private set; }
        public long ChannelId { get; private set; }

        public static async Task<Fixture> Create()
        {
            var fixture = new Fixture { };
            fixture.Factory = new RecordingFactory(fixture.Gateway);
            var db = fixture.Database;
            var providerUser = new User { FullName = "Provider", Email = "p@example.test", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
            var traveler = new User { Id = TravelerId, FullName = "Traveler", Email = "t@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active };
            db.Users.AddRange(traveler, providerUser);
            await db.SaveChangesAsync();
            var provider = ServiceProvider.Create("Da Nang Ride", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
            provider.AssignAccount(providerUser);
            db.ServiceProviders.Add(provider);
            var vehicle = CommercialService.Create(provider, CommercialService.CategoryVehicle, "Honda Vision", 200_000m,
                CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Submitted);
            vehicle.SetPaymentPolicy(CommercialService.PaymentPolicyFull, null, Submitted);
            db.CommercialServices.Add(vehicle);
            var channel = OperatorPaymentChannel.Create(providerUser.Id, Submitted);
            channel.SetCredentialRefs("ref:client-id", "ref:api-key", "ref:checksum-key",
                "0123456789", "PARTNER", "970436", Submitted);
            channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Submitted);
            db.OperatorPaymentChannels.Add(channel);
            await db.SaveChangesAsync();
            var booking = ServiceBooking.CreatePendingRequest(TravelerId, vehicle.Id, Day, null, 1, 200_000m, Submitted,
                paymentPolicy: CommercialService.PaymentPolicyFull, depositPercent: null);
            booking.SetSubmission(Guid.NewGuid(), new string('a', 64), "Traveler", "0905123456", "t@example.test");
            booking.TryAccept(providerUser.Id, Accepted).Should().BeTrue();
            db.ServiceBookings.Add(booking);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            fixture.BookingId = booking.Id;
            fixture.ChannelId = channel.Id;
            return fixture;
        }

        public Task<Result<ServicePaymentLinkDto>> CreateAsync(DateTimeOffset now, long travelerId = TravelerId,
            string role = nameof(UserRole.Traveler))
        {
            Database.ChangeTracker.Clear();
            var handler = new CreateServicePaymentLinkHandler(Database,
                new FakeCurrentUserService { UserId = travelerId, Role = role },
                new FakeDateTimeProvider { UtcNow = now },
                Mock.Of<IServiceProviderRequestLock>(),
                new FakePaymentCredentialProtector(),
                Factory,
                new PaymentOptions());
            return handler.Handle(new CreateServicePaymentLink(BookingId), default);
        }

        public async Task ExpireBookingAsync()
        {
            var booking = await Database.ServiceBookings.SingleAsync(item => item.Id == BookingId);
            booking.TryExpirePayment(Deadline).Should().BeTrue();
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
        }

        public async Task DisableChannelAsync()
        {
            (await Database.OperatorPaymentChannels.SingleAsync()).Disable(Accepted);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
        }

        public Task<ServicePaymentAttempt> SingleAttemptAsync() =>
            Database.ServicePaymentAttempts.AsNoTracking().SingleAsync();

        public Task<List<ServicePaymentAttempt>> AttemptsAsync() =>
            Database.ServicePaymentAttempts.AsNoTracking().ToListAsync();

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    public sealed class RecordingFactory(RecordingGateway gateway) : IOperatorPaymentGatewayFactory
    {
        public List<OperatorChannelSnapshot> Snapshots { get; } = [];

        public IPaymentGateway Create(OperatorChannelSnapshot snapshot)
        {
            Snapshots.Add(snapshot);
            return gateway;
        }
    }

    public sealed class RecordingGateway : IPaymentGateway
    {
        public List<PaymentLinkRequest> Created { get; } = [];
        public List<PaymentLinkCancellationRequest> Cancelled { get; } = [];
        public bool FailNextCreate { get; set; }
        public bool FailCancel { get; set; }
        public PaymentGateway Gateway => PaymentGateway.PayOS;

        public Task<PaymentLinkResult> CreatePaymentLinkAsync(PaymentLinkRequest request, CancellationToken cancellationToken)
        {
            Created.Add(request);
            if (FailNextCreate)
            {
                FailNextCreate = false;
                throw new HttpRequestException("payOS timed out");
            }

            return Task.FromResult(new PaymentLinkResult($"link-{request.OrderCode}", $"https://pay.example/{request.OrderCode}",
                request.ExpiresAtUtc));
        }

        public Task CancelPaymentLinkAsync(PaymentLinkCancellationRequest request, CancellationToken cancellationToken)
        {
            Cancelled.Add(request);
            return FailCancel ? throw new HttpRequestException("payOS unavailable") : Task.CompletedTask;
        }

        public Task<RefundSubmissionResult> SubmitRefundAsync(RefundSubmissionRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new RefundSubmissionResult(false));
    }
}