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
}