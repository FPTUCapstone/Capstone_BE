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
            channelId, now, AuditOutcome.Success, "No local payment transaction matches the signed order code.",
            afterData: detail));
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}