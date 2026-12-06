using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.Features.Traveler.Payments.Webhook;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Traveler.Payments;

/// <summary>
/// P2-TM74-1: platform PayOS webhook rejection branches (non-"00" code, operator-collected
/// payment routed to the platform webhook) and unmatched platform callbacks must be audited.
/// </summary>
public sealed class ProcessPayOsWebhookHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private const string ChecksumKey = "platform-checksum-key-1";

    private static ProcessPayOsWebhookCommandHandler BuildHandler(
        TestDbContext db, FakePaymentCompletionProcessor? completer = null)
    {
        var options = new PaymentOptions { PayOs = new PayOsOptions { ChecksumKey = ChecksumKey } };
        return new ProcessPayOsWebhookCommandHandler(
            completer ?? new FakePaymentCompletionProcessor(), options, db);
    }

    private static long SeedPlatformPendingTransaction(TestDbContext db, long orderCode)
    {
        var booking = Booking.Restore(1, 1, 100, 1, 100_000m, BookingStatus.PendingPayment,
            PaymentStatus.Unpaid, Booking.DefaultCancellationPolicySnapshot);
        db.Bookings.Add(booking);
        var payment = PaymentTransaction.Create(1, PaymentGateway.PayOS, 100_000m, orderCode,
            Now, paymentLinkId: "link-id-001");
        db.PaymentTransactions.Add(payment);
        db.SaveChangesAsync(default).GetAwaiter().GetResult();
        return payment.Id;
    }

    private static long SeedOperatorDirectPendingTransaction(TestDbContext db, long orderCode)
    {
        var booking = Booking.Restore(2, 1, 100, 1, 100_000m, BookingStatus.PendingPayment,
            PaymentStatus.Unpaid, Booking.DefaultCancellationPolicySnapshot);
        booking.StampPaymentFlow(PaymentFlow.OperatorDirect);
        db.Bookings.Add(booking);
        var payment = PaymentTransaction.Create(2, PaymentGateway.PayOS, 100_000m, orderCode,
            Now, paymentLinkId: "link-id-002");
        db.PaymentTransactions.Add(payment);
        db.SaveChangesAsync(default).GetAwaiter().GetResult();
        return payment.Id;
    }

    private static PayOsWebhookPayload BuildPayload(
        long orderCode, decimal amount, string code = "00", string dataCode = "00")
    {
        var data = new PayOsWebhookData(
            OrderCode: orderCode,
            Amount: amount,
            Description: "Test payment",
            AccountNumber: "123456789",
            Reference: "ref-001",
            TransactionDateTime: "2026-11-25T12:00:00+07:00",
            Currency: "VND",
            PaymentLinkId: "link-id-001",
            Code: dataCode,
            Desc: "Thanh cong");

        var signature = ComputeHmac(data, ChecksumKey);
        return new PayOsWebhookPayload(Code: code, Desc: "00", Data: data, Signature: signature);
    }

    private static string ComputeHmac(PayOsWebhookData data, string checksumKey)
    {
        var dict = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["amount"] = ((long)data.Amount).ToString(),
            ["description"] = data.Description ?? string.Empty,
            ["orderCode"] = data.OrderCode.ToString(),
            ["currency"] = data.Currency ?? "VND",
            ["accountNumber"] = data.AccountNumber ?? string.Empty,
            ["reference"] = data.Reference ?? string.Empty,
            ["transactionDateTime"] = data.TransactionDateTime ?? string.Empty,
            ["paymentLinkId"] = data.PaymentLinkId ?? string.Empty,
            ["code"] = data.Code ?? string.Empty,
            ["desc"] = data.Desc ?? string.Empty,
        };

        var sb = new StringBuilder();
        foreach (var (k, v) in dict)
        {
            if (sb.Length > 0) sb.Append('&');
            sb.Append(k).Append('=').Append(v);
        }

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(checksumKey));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexStringLower(hash);
    }

    [Fact]
    public async Task NonSuccessCode_AuditsTheRejection()
    {
        await using var db = TestDbContext.Create();
        SeedPlatformPendingTransaction(db, 20261125001L);
        var completer = new FakePaymentCompletionProcessor();
        var handler = BuildHandler(db, completer);
        var payload = BuildPayload(20261125001L, 100_000m, code: "01", dataCode: "01");

        var result = await handler.Handle(new ProcessPayOsWebhookCommand(payload), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PaymentErrorCodes.PaymentCallbackInvalid);
        completer.CompleteCallCount.Should().Be(0);
        var audit = await db.AuditLogs.SingleAsync();
        audit.ActionType.Should().Be(AuditActionTypes.PaymentCallbackRejected);
        audit.Result.Should().Be(AuditOutcome.Failure);
        audit.AffectedEntityId.Should().BeNull();
    }

    [Fact]
    public async Task OperatorPaymentRoutedToPlatformWebhook_AuditsTheRejection()
    {
        await using var db = TestDbContext.Create();
        SeedOperatorDirectPendingTransaction(db, 20261125002L);
        var completer = new FakePaymentCompletionProcessor();
        var handler = BuildHandler(db, completer);
        var payload = BuildPayload(20261125002L, 100_000m);

        var result = await handler.Handle(new ProcessPayOsWebhookCommand(payload), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PaymentErrorCodes.PaymentCallbackInvalid);
        completer.CompleteCallCount.Should().Be(0);
        var audit = await db.AuditLogs.SingleAsync();
        audit.ActionType.Should().Be(AuditActionTypes.PaymentCallbackRejected);
        audit.Result.Should().Be(AuditOutcome.Failure);
        audit.AffectedEntityId.Should().BeNull();
    }

    [Fact]
    public async Task UnmatchedPlatformOrderCode_RecordsUnmatchedAuditAndAcksProbe()
    {
        await using var db = TestDbContext.Create();
        var completer = new FakePaymentCompletionProcessor
        {
            ResultToReturn = Result.Failure<PaymentCompletionResult>(
                PaymentErrorCodes.PaymentNotFound, "Payment transaction was not found.")
        };
        var handler = BuildHandler(db, completer);
        var payload = BuildPayload(20261125999L, 100_000m);

        var result = await handler.Handle(new ProcessPayOsWebhookCommand(payload), default);

        result.IsSuccess.Should().BeTrue();
        var audit = await db.AuditLogs.SingleAsync();
        audit.ActionType.Should().Be(AuditActionTypes.PaymentCallbackUnmatched);
        audit.AffectedEntity.Should().Be(AuditEntityTypes.PaymentTransaction);
        audit.AffectedEntityId.Should().BeNull();
        audit.Result.Should().Be(AuditOutcome.Success);
        using var detail = JsonDocument.Parse(audit.AfterData!);
        detail.RootElement.GetProperty("orderCode").GetInt64().Should().Be(20261125999L);
    }
}