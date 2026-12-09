using System.Security.Cryptography;
using System.Text;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Moq;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.Features.Traveler.Payments.Webhook;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.CommercialServices.Payments;

/// <summary>TM-231 plan C5: payOS webhooks for service payments (spec §12.3 C4–C7).</summary>
public sealed class ServicePaymentWebhookTests
{
    private const string KeyV1 = "provider-checksum-v1";
    private const string LinkId = "link-svc-1";
    private static readonly DateTimeOffset Submitted = DateTimeOffset.Parse("2026-12-09T01:00:00Z");
    private static readonly DateTimeOffset Accepted = Submitted.AddHours(1);
    private static readonly DateTimeOffset Now = Accepted.AddMinutes(10);

    [Fact]
    public async Task ASignedWebhookOnTheAttemptsChannel_ConfirmsTheBooking()
    {
        await using var fixture = await Fixture.Create();

        var result = await fixture.OnChannelAsync(fixture.Signed());

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await fixture.BookingAsync()).Status.Should().Be(ServiceBooking.Confirmed);
        (await fixture.AttemptAsync()).Status.Should().Be(ServicePaymentAttempt.Success);
    }

    [Fact]
    public async Task RotatedChannelCredentials_StillVerifyALinkCreatedBefore()
    {
        // C4: the attempt keeps the checksum key it was created with.
        await using var fixture = await Fixture.Create();
        await fixture.RotateChannelKeyAsync("provider-checksum-v2");

        var result = await fixture.OnChannelAsync(fixture.Signed());

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await fixture.BookingAsync()).Status.Should().Be(ServiceBooking.Confirmed);
    }

    [Fact]
    public async Task AReplayedWebhook_IsAcknowledged_WithoutASecondNotice()
    {
        await using var fixture = await Fixture.Create();
        await fixture.OnChannelAsync(fixture.Signed());

        var replay = await fixture.OnChannelAsync(fixture.Signed());

        replay.IsSuccess.Should().BeTrue();
        (await fixture.NotificationCountAsync()).Should().Be(2);
    }

    public static TheoryData<string, string> Rejections => new()
    {
        { "channel", PaymentCallbackAuditReasons.OperatorChannelMismatch },
        { "signature", PaymentCallbackAuditReasons.InvalidSignature },
        { "amount", PaymentCallbackAuditReasons.AmountMismatch },
        { "currency", PaymentCallbackAuditReasons.OperatorLinkMismatch },
        { "link", PaymentCallbackAuditReasons.OperatorLinkMismatch },
        { "code", PaymentCallbackAuditReasons.OperatorNonSuccessCode },
    };

    [Theory]
    [MemberData(nameof(Rejections))]
    public async Task AnInvalidWebhook_IsRejectedAndAudited_WithoutAnyStateChange(string defect, string auditReason)
    {
        await using var fixture = await Fixture.Create();
        var payload = defect switch
        {
            "signature" => fixture.Signed(key: "someone-elses-key"),
            "amount" => fixture.Signed(amount: 199_999),
            "currency" => fixture.Signed(currency: "USD"),
            "link" => fixture.Signed(linkId: "link-other"),
            "code" => fixture.Signed(dataCode: "01"),
            _ => fixture.Signed(),
        };

        var result = defect == "channel"
            ? await fixture.OnChannelAsync(payload, await fixture.AddOtherChannelAsync())
            : await fixture.OnChannelAsync(payload);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PaymentErrorCodes.PaymentCallbackInvalid);
        (await fixture.RejectionReasonsAsync()).Should().Contain(auditReason);
        (await fixture.BookingAsync()).Status.Should().Be(ServiceBooking.AwaitingPayment);
        (await fixture.AttemptAsync()).Status.Should().Be(ServicePaymentAttempt.Pending);
    }

    [Fact]
    public async Task AServicePaymentOnThePlatformWebhook_IsRejectedAndAudited()
    {
        await using var fixture = await Fixture.Create();
        var platform = new ProcessPayOsWebhookCommandHandler(new FakePaymentCompletionProcessor(),
            new PaymentOptions { PayOs = new PayOsOptions { ChecksumKey = "platform-key" } }, fixture.Database,
            new FakeDateTimeProvider { UtcNow = Now });

        var result = await platform.Handle(new ProcessPayOsWebhookCommand(fixture.Signed(key: "platform-key")), default);

        result.IsSuccess.Should().BeFalse();
        (await fixture.RejectionReasonsAsync()).Should().Contain(PaymentCallbackAuditReasons.ServicePaymentOnPlatformWebhook);
        (await fixture.AttemptAsync()).Status.Should().Be(ServicePaymentAttempt.Pending);
    }

    /// <summary>The audit texts are internal to the Application project; the tests pin the visible ones.</summary>
    private static class PaymentCallbackAuditReasons
    {
        public const string InvalidSignature = "Invalid PayOS signature.";
        public const string AmountMismatch = "Gateway amount does not match transaction amount.";
        public const string OperatorChannelMismatch = "The payment does not belong to this operator channel.";
        public const string OperatorLinkMismatch = "The payment notification does not match its saved payment link.";
        public const string OperatorNonSuccessCode = "Only a successful payment notification can complete this payment.";
        public const string ServicePaymentOnPlatformWebhook = "This service payment requires its provider channel webhook.";
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public TestDbContext Database { get; } = TestDbContext.Create();
        private long _channelId;
        private long _bookingId;
        private ServicePaymentAttempt _attempt = null!;

        public static async Task<Fixture> Create()
        {
            var fixture = new Fixture();
            var db = fixture.Database;
            var providerUser = new User { FullName = "Provider", Email = "p@example.test", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
            db.Users.AddRange(providerUser,
                new User { Id = 10, FullName = "Traveler", Email = "t@example.test", Role = UserRole.Traveler, Status = AccountStatus.Active });
            await db.SaveChangesAsync();
            var provider = ServiceProvider.Create("Da Nang Ride", CommercialService.CategoryVehicle, ServiceProvider.StatusActive);
            provider.AssignAccount(providerUser);
            db.ServiceProviders.Add(provider);
            var vehicle = CommercialService.Create(provider, CommercialService.CategoryVehicle, "Honda Vision", 200_000m,
                CommercialService.PriceUnitPerDay, CommercialService.AvailabilityAvailable, "VND", true, null, null, null, Submitted);
            vehicle.SetPaymentPolicy(CommercialService.PaymentPolicyFull, null, Submitted);
            db.CommercialServices.Add(vehicle);
            var channel = OperatorPaymentChannel.Create(providerUser.Id, Submitted);
            channel.SetCredentialRefs("ref:client", "ref:api", $"ref:{KeyV1}", "0123456789", "PARTNER", "970436", Submitted);
            channel.MarkReady("0123456789", "PARTNER", "970436", "https://api.example.test/webhooks/payos", Submitted);
            db.OperatorPaymentChannels.Add(channel);
            await db.SaveChangesAsync();
            var booking = ServiceBooking.CreatePendingRequest(10, vehicle.Id, Submitted.AddDays(5), null, 1, 200_000m, Submitted,
                paymentPolicy: CommercialService.PaymentPolicyFull, depositPercent: null);
            booking.SetSubmission(Guid.NewGuid(), new string('a', 64), "Traveler", "0905123456", "t@example.test");
            booking.TryAccept(providerUser.Id, Accepted).Should().BeTrue();
            db.ServiceBookings.Add(booking);
            await db.SaveChangesAsync();
            var attempt = ServicePaymentAttempt.Create(booking.Id, PaymentGateway.PayOS, 200_000, channel.Id,
                channel.ChannelVersion, channel.ChecksumKeyRef, Accepted, Accepted.AddMinutes(15));
            attempt.AttachLink(LinkId, "https://pay.example", Accepted);
            db.ServicePaymentAttempts.Add(attempt);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            fixture._channelId = channel.Id;
            fixture._bookingId = booking.Id;
            fixture._attempt = attempt;
            return fixture;
        }

        public PayOsWebhookPayload Signed(string key = KeyV1, long? amount = null, string currency = "VND",
            string linkId = LinkId, string dataCode = "00")
        {
            var data = new PayOsWebhookData(_attempt.OrderCode, amount ?? _attempt.AmountVnd, $"TM SB{_bookingId}",
                "0123456789", "FT2612090001", "2026-12-09 09:05:00", currency, linkId, dataCode, "success");
            return new PayOsWebhookPayload("00", "success", data, Sign(data, key));
        }

        public Task<Result<bool>> OnChannelAsync(PayOsWebhookPayload payload, long? channelId = null)
        {
            Database.ChangeTracker.Clear();
            var clock = new FakeDateTimeProvider { UtcNow = Now };
            var completion = new ServicePaymentCompletion(Database, Mock.Of<IServiceProviderRequestLock>(), clock);
            var handler = new ProcessOperatorPayOsWebhookCommandHandler(Database, new FakePaymentCredentialProtector(),
                new FakePaymentCompletionProcessor(), clock, completion);
            return handler.Handle(new ProcessOperatorPayOsWebhookCommand(channelId ?? _channelId, payload), default);
        }

        public async Task RotateChannelKeyAsync(string newKey)
        {
            var channel = await Database.OperatorPaymentChannels.SingleAsync(item => item.Id == _channelId);
            channel.SetCredentialRefs("ref:client", "ref:api", $"ref:{newKey}", "0123456789", "PARTNER", "970436", Now);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
        }

        public async Task<long> AddOtherChannelAsync()
        {
            var other = OperatorPaymentChannel.Create(999, Submitted);
            other.SetCredentialRefs("ref:client-2", "ref:api-2", $"ref:{KeyV1}", "9999999999", "OTHER", "970436", Submitted);
            other.MarkReady("9999999999", "OTHER", "970436", "https://api.example.test/webhooks/payos", Submitted);
            Database.OperatorPaymentChannels.Add(other);
            await Database.SaveChangesAsync();
            Database.ChangeTracker.Clear();
            return other.Id;
        }

        public Task<ServiceBooking> BookingAsync() =>
            Database.ServiceBookings.AsNoTracking().SingleAsync(item => item.Id == _bookingId);

        public Task<ServicePaymentAttempt> AttemptAsync() =>
            Database.ServicePaymentAttempts.AsNoTracking().SingleAsync(item => item.Id == _attempt.Id);

        public Task<int> NotificationCountAsync() => Database.Notifications.CountAsync();

        public Task<List<string?>> RejectionReasonsAsync() => Database.AuditLogs.AsNoTracking()
            .Where(log => log.ActionType == AuditActionTypes.PaymentCallbackRejected)
            .Select(log => log.Reason).ToListAsync();

        public ValueTask DisposeAsync() => Database.DisposeAsync();

        private static string Sign(PayOsWebhookData data, string key)
        {
            var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["amount"] = ((long)data.Amount).ToString(),
                ["description"] = data.Description ?? string.Empty,
                ["orderCode"] = data.OrderCode.ToString(),
                ["currency"] = data.Currency ?? string.Empty,
                ["accountNumber"] = data.AccountNumber ?? string.Empty,
                ["reference"] = data.Reference ?? string.Empty,
                ["transactionDateTime"] = data.TransactionDateTime ?? string.Empty,
                ["paymentLinkId"] = data.PaymentLinkId ?? string.Empty,
                ["code"] = data.Code ?? string.Empty,
                ["desc"] = data.Desc ?? string.Empty,
            };
            var text = string.Join('&', fields.Select(pair => $"{pair.Key}={pair.Value}"));
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(key));
            return Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }
    }
}