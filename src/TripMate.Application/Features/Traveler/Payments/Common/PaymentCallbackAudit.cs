using System.Text.Json;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Payments.Common;

internal static class PaymentCallbackAudit
{
    internal const string InvalidSignature = "Invalid PayOS signature.";
    internal const string AmountMismatch = "Gateway amount does not match transaction amount.";
    internal const string CurrencyMismatch = "Gateway currency does not match transaction currency.";
    internal const string NonSuccessCode = "Only successful payment notifications are accepted.";
    internal const string OperatorChannelMismatch = "The payment does not belong to this operator channel.";
    internal const string OperatorLinkMismatch = "The payment notification does not match its saved payment link.";
    internal const string OperatorNonSuccessCode = "Only a successful payment notification can complete this payment.";
    internal const string OperatorPaymentOnPlatformWebhook = "This payment requires its operator channel webhook.";
    internal const string ServicePaymentOnPlatformWebhook = "This service payment requires its provider channel webhook.";
    internal const string UnmatchedOrderCodeReason = "No local payment transaction matches the signed order code.";

    internal static async Task RecordRejectionAsync(
        IApplicationDbContext dbContext,
        long? transactionId,
        DateTimeOffset now,
        string reason,
        CancellationToken cancellationToken)
    {
        dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
            actorUserId: null, AuditActionTypes.PaymentCallbackRejected, AuditEntityTypes.PaymentTransaction,
            transactionId, now, AuditOutcome.Failure, reason));
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    internal static async Task RecordUnmatchedAsync(
        IApplicationDbContext dbContext,
        long channelId,
        string channelStatus,
        long orderCode,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var detail = JsonSerializer.Serialize(new { orderCode, channelStatus });
        dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
            actorUserId: null, AuditActionTypes.PaymentCallbackUnmatched, AuditEntityTypes.OperatorPaymentChannel,
            channelId, now, AuditOutcome.Success, UnmatchedOrderCodeReason,
            afterData: detail));
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    internal static async Task RecordPlatformUnmatchedAsync(
        IApplicationDbContext dbContext,
        long orderCode,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var detail = JsonSerializer.Serialize(new { orderCode });
        dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
            actorUserId: null, AuditActionTypes.PaymentCallbackUnmatched, AuditEntityTypes.PaymentTransaction,
            affectedEntityId: null, now, AuditOutcome.Success, UnmatchedOrderCodeReason,
            afterData: detail));
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}