using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Payments;

/// <summary>TM-231 plan C6: mock-complete (C13) and the server-side status sync (C15).</summary>
public sealed class ServicePaymentStatusTests
{
    private const long TravelerId = 10;
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-12-09T01:00:00Z");
    private static readonly DateTimeOffset Accepted = Submitted.AddHours(1);
    private static readonly DateTimeOffset Now = Accepted.AddMinutes(10);

    [Fact]
    public async Task MockComplete_InMockMode_ConfirmsThroughTheSharedCompletion()
    {
        await using var fixture = await Fixture.Create(PaymentGateway.Mock);

        var result = await fixture.Handler(provider: "Mock").Handle(new MockCompleteServicePayment(fixture.BookingId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Status.Should().Be(ServiceBooking.Confirmed);
        result.Value.PaymentStatus.Should().Be(ServiceBooking.PaymentStatusPaid);
        (await fixture.AttemptAsync()).GatewayReference.Should().Be($"MOCK-{fixture.OrderCode}");
    }

    [Theory]
    [InlineData("PayOS", PaymentGateway.Mock)]   // the server is not in mock mode
    [InlineData("Mock", PaymentGateway.PayOS)]   // the attempt went to the real gateway
    public async Task MockComplete_OutsideMockMode_IsNotFound(string provider, PaymentGateway attemptGateway)
    {
        await using var fixture = await Fixture.Create(attemptGateway);

        var result = await fixture.Handler(provider).Handle(new MockCompleteServicePayment(fixture.BookingId), default);

        result.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
        (await fixture.BookingAsync()).Status.Should().Be(ServiceBooking.AwaitingPayment);
    }

    [Fact]
    public async Task MockComplete_ByAnotherTraveler_IsNotFound()
    {
        await using var fixture = await Fixture.Create(PaymentGateway.Mock);

        var result = await fixture.Handler("Mock", travelerId: 11).Handle(new MockCompleteServicePayment(fixture.BookingId), default);

        result.ErrorCode.Should().Be(ProviderRequestErrors.NotFound);
    }

    [Fact]
    public async Task Sync_WhenTheGatewayReportsThePaidAmount_ConfirmsWithTheGatewayPaidTime()
    {
        await using var fixture = await Fixture.Create(PaymentGateway.PayOS);
        fixture.Gateway.Status = new PaymentLinkStatus(fixture.OrderCode, 200_000, 200_000, "PAID", "link-1", "FT001",
            Accepted.AddMinutes(7));

        var result = await fixture.Handler().Handle(new SyncServicePayment(fixture.BookingId), default);

        result.Value.Status.Should().Be(ServiceBooking.Confirmed);
        (await fixture.BookingAsync()).PaidAtUtc.Should().Be(Accepted.AddMinutes(7));
        fixture.Factory.Snapshots.Single().ClientId.Should().Be("client");
    }

    [Fact]
    public async Task Sync_WhenNotPaid_LeavesTheBookingAwaitingPayment()
    {
        // C15: the return URL never confirms; only a verified webhook or this server-side check does.
        await using var fixture = await Fixture.Create(PaymentGateway.PayOS);
        fixture.Gateway.Status = new PaymentLinkStatus(fixture.OrderCode, 200_000, 0, "PENDING", "link-1", null, null);

        var result = await fixture.Handler().Handle(new SyncServicePayment(fixture.BookingId), default);

        result.Value.Status.Should().Be(ServiceBooking.AwaitingPayment);
    }

    [Fact]
    public async Task Sync_IgnoresAGatewayAnswerForAnotherAmount()
    {
        await using var fixture = await Fixture.Create(PaymentGateway.PayOS);
        fixture.Gateway.Status = new PaymentLinkStatus(fixture.OrderCode, 1_000, 1_000, "PAID", "link-1", "FT001", Now);

        var result = await fixture.Handler().Handle(new SyncServicePayment(fixture.BookingId), default);

        result.Value.Status.Should().Be(ServiceBooking.AwaitingPayment);
    }

    [Fact]
    public async Task Sync_WhenTheGatewayIsDown_ReportsUnavailable()
    {
        await using var fixture = await Fixture.Create(PaymentGateway.PayOS);
        fixture.Gateway.Fail = true;

        var result = await fixture.Handler().Handle(new SyncServicePayment(fixture.BookingId), default);

        result.ErrorCode.Should().Be(TripMate.Application.Features.CommercialServices.Common.CommercialServiceErrorCodes.PaymentGatewayUnavailable);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private TestDbContext Database { get; } = TestDbContext.Create();
        public StatusGateway Gateway { get; } = new();
        public CreateServicePaymentLinkTests.RecordingFactory Factory { get; private set; } = null!;
        public long BookingId { get; private set; }
        public long OrderCode { get; private set; }
        private long _attemptId;

        public static async Task<Fixture> Create(PaymentGateway attemptGateway)
        {
            var fixture = new Fixture();
            fixture.Factory = new CreateServicePaymentLinkTests.RecordingFactory(fixture.Gateway);
            var db = fixture.Database;
            var providerUser = new User { FullName = "Provider", Email = "p@example.test", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
            db.Users.AddRange(providerUser,
                new User { Id = TravelerId, FullName = "Traveler", Email = "t@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active },
                new User { Id = 11, FullName = "Other", Email = "o@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active });
            await db.SaveChangesAsync();
            var provider = ServiceProvider.Create("Da Nang Ride", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
            provider.AssignAccount(providerUser);
            db.ServiceProviders.Add(provider);
            var vehicle = CommercialService.Create(provider, CommercialService.CategoryVehicle, "Honda Vision", 200_000m,
                CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Submitted);
            vehicle.SetPaymentPolicy(CommercialService.PaymentPolicyFull, null, Submitted);
            db.CommercialServices.Add(vehicle);
            var channel = OperatorPaymentChannel.Create(providerUser.Id, Submitted);
            channel.SetCredentialRefs("ref:client", "ref:api", "ref:checksum", "0123456789", "PARTNER", "970436", Submitted);
            channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Submitted);
            db.OperatorPaymentChannels.Add(channel);
            await db.SaveChangesAsync();
            var booking = ServiceBooking.CreatePendingRequest(TravelerId, vehicle.Id, Submitted.AddDays(5), null, 1, 200_000m,
                Submitted, paymentPolicy: CommercialService.PaymentPolicyFull, depositPercent: null);
            booking.SetSubmission(Guid.NewGuid(), new string('a', 64), "Traveler", "0905123456", "t@example.test");
            booking.TryAccept(providerUser.Id, Accepted).Should().BeTrue();
            db.ServiceBookings.Add(booking);
            await db.SaveChangesAsync();
            var attempt = ServicePaymentAttempt.Create(booking.Id, attemptGateway, 200_000, channel.Id, channel.ChannelVersion,
                channel.ChecksumKeyRef, Accepted, Accepted.AddMinutes(15));
            attempt.AttachLink("link-1", "https://pay.example", Accepted);
            db.ServicePaymentAttempts.Add(attempt);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            fixture.BookingId = booking.Id;
            fixture.OrderCode = attempt.OrderCode;
            fixture._attemptId = attempt.Id;
            return fixture;
        }

        public ServicePaymentStatusHandler Handler(string provider = "PayOS", long travelerId = TravelerId)
        {
            Database.ChangeTracker.Clear();
            var clock = new FakeDateTimeProvider { UtcNow = Now };
            var completion = new ServicePaymentCompletion(Database, Mock.Of<IServiceProviderRequestLock>(), clock);
            return new ServicePaymentStatusHandler(Database,
                new FakeCurrentUserService { UserId = travelerId, Role = nameof(UserRole.Traveler) }, clock,
                new FakePaymentCredentialProtector(), Factory, new PaymentOptions { Provider = provider }, completion);
        }

        public Task<ServiceBooking> BookingAsync() =>
            Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == BookingId);

        public Task<ServicePaymentAttempt> AttemptAsync() =>
            Database.ServicePaymentAttempts.AsNoTracking().SingleAsync(item => item.Id == _attemptId);

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    public sealed class StatusGateway : IPaymentGateway
    {
        public PaymentLinkStatus? Status { get; set; }
        public bool Fail { get; set; }
        public PaymentGateway Gateway => PaymentGateway.PayOS;

        public Task<PaymentLinkResult> CreatePaymentLinkAsync(PaymentLinkRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PaymentLinkStatus?> GetPaymentLinkStatusAsync(long orderCode, CancellationToken cancellationToken) =>
            Fail ? throw new HttpRequestException("payOS unavailable") : Task.FromResult(Status);

        public Task<RefundSubmissionResult> SubmitRefundAsync(RefundSubmissionRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new RefundSubmissionResult(false));
    }
}