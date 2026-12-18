using System.Globalization;
using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Payments;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Payments.Webhook;

public record ProcessOperatorPayOsWebhookCommand(
    long ChannelId,
    PayOsWebhookPayload Payload,
    string? RawBody = null) : IRequest<Result<bool>>;

public sealed class ProcessOperatorPayOsWebhookCommandHandler(
    IApplicationDbContext dbContext,
    IPaymentCredentialProtector credentialProtector,
    IPaymentCompletionProcessor completionProcessor,
    IDateTimeProvider? clock = null,
    ServicePaymentCompletion? serviceCompletion = null)
    : IRequestHandler<ProcessOperatorPayOsWebhookCommand, Result<bool>>
{
    public async Task<Result<bool>> Handle(
        ProcessOperatorPayOsWebhookCommand request,
        CancellationToken cancellationToken)
    {
        var receivedAtUtc = clock?.UtcNow ?? DateTimeOffset.UtcNow;
        var payload = request.Payload;
        if (payload?.Data is null)
        {
            return Result.Failure<bool>(
                PaymentErrorCodes.PaymentCallbackInvalid, "Invalid PayOS webhook payload structure.");
        }
        if (string.IsNullOrWhiteSpace(payload.Signature))
        {
            await PaymentCallbackAudit.RecordRejectionAsync(dbContext, transactionId: null,
                receivedAtUtc, PaymentCallbackAudit.InvalidSignature, cancellationToken);
            return Invalid(PaymentCallbackAudit.InvalidSignature);
        }

        if (CommissionPaymentAttempt.IsCommissionOrderCode(payload.Data.OrderCode))
            return Invalid("Commission payments require the platform webhook.");
        if (ServicePaymentAttempt.IsServiceOrderCode(payload.Data.OrderCode))
        {
            var serviceAttempt = await dbContext.ServicePaymentAttempts.AsNoTracking()
                .FirstOrDefaultAsync(attempt => attempt.OrderCode == payload.Data.OrderCode, cancellationToken);
            // Without a local attempt the code below verifies it as a registration sample of the channel.
            if (serviceAttempt is not null)
                return await HandleServicePaymentAsync(request.ChannelId, payload, serviceAttempt, receivedAtUtc, cancellationToken);
        }
        var transaction = await dbContext.PaymentTransactions.AsNoTracking().Include(t => t.Booking)
            .FirstOrDefaultAsync(t => t.OrderCode == payload.Data.OrderCode, cancellationToken);
        string? protectedKey;
        string? unmatchedChannelStatus = null;
        if (transaction is not null)
        {
            if (transaction.Booking.PaymentFlow != PaymentFlow.OperatorDirect
                || transaction.OperatorChannelId != request.ChannelId
                || transaction.OperatorChannelVersion is not > 0 || string.IsNullOrWhiteSpace(transaction.OperatorChecksumKeyRef))
            {
                await PaymentCallbackAudit.RecordRejectionAsync(dbContext, transaction.Id,
                    receivedAtUtc, PaymentCallbackAudit.OperatorChannelMismatch, cancellationToken);
                return Invalid(PaymentCallbackAudit.OperatorChannelMismatch);
            }
            protectedKey = transaction.OperatorChecksumKeyRef;
        }
        else
        {
            // payOS can send a registration sample before the channel is approved.
            var channel = await dbContext.OperatorPaymentChannels.AsNoTracking()
                .Select(channel => new { channel.Id, channel.Status, channel.ChecksumKeyRef })
                .FirstOrDefaultAsync(c => c.Id == request.ChannelId, cancellationToken);
            if (channel is null || channel.Status == OperatorPaymentChannel.StatusDisabled)
                return Invalid("Payment channel is not available for verification.");
            protectedKey = channel.ChecksumKeyRef;
            unmatchedChannelStatus = channel.Status;
        }

        string checksumKey;
        try
        {
            checksumKey = credentialProtector.Unprotect(protectedKey!);
        }

        catch (Exception)
        {
            return Result.Failure<bool>(
                PaymentErrorCodes.PaymentCallbackInvalid, "Could not verify webhook signature.");
        }

        if (string.IsNullOrWhiteSpace(checksumKey)) return Invalid("Webhook verification key is missing.");
        if (!ProcessPayOsWebhookCommandHandler.VerifyPayOsSignature(
                payload.Data, payload.Signature, checksumKey))
        {
            await PaymentCallbackAudit.RecordRejectionAsync(dbContext, transactionId: null,
                receivedAtUtc, PaymentCallbackAudit.InvalidSignature, cancellationToken);
            return Invalid(PaymentCallbackAudit.InvalidSignature);
        }

        if (transaction is null)
        {
            await PaymentCallbackAudit.RecordUnmatchedAsync(dbContext, request.ChannelId, unmatchedChannelStatus!,
                payload.Data.OrderCode, receivedAtUtc, cancellationToken);
            return Result.Success(true);
        }
        if (transaction.Amount != payload.Data.Amount)
        {
            await PaymentCallbackAudit.RecordRejectionAsync(dbContext, transaction.Id,
                receivedAtUtc, PaymentCallbackAudit.AmountMismatch, cancellationToken);
            return Invalid("The payment notification does not match its saved payment link.");
        }
        if (string.IsNullOrWhiteSpace(payload.Data.Currency)
            || !string.Equals(transaction.Currency, payload.Data.Currency, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(transaction.PaymentLinkId)
            || !string.Equals(transaction.PaymentLinkId, payload.Data.PaymentLinkId, StringComparison.Ordinal))
        {
            await PaymentCallbackAudit.RecordRejectionAsync(dbContext, transaction.Id,
                receivedAtUtc, PaymentCallbackAudit.OperatorLinkMismatch, cancellationToken);
            return Invalid(PaymentCallbackAudit.OperatorLinkMismatch);
        }
        if (payload.Code != "00" || payload.Data.Code != "00")
        {
            await PaymentCallbackAudit.RecordRejectionAsync(dbContext, transaction.Id,
                receivedAtUtc, PaymentCallbackAudit.OperatorNonSuccessCode, cancellationToken);
            return Invalid(PaymentCallbackAudit.OperatorNonSuccessCode);
        }

        var rawResponse = !string.IsNullOrWhiteSpace(request.RawBody)
            ? request.RawBody
            : JsonSerializer.Serialize(payload);

        var completionResult = await completionProcessor.CompleteAsync(
            transactionId: transaction.Id,
            orderCode: payload.Data.OrderCode,
            outcome: PaymentTransactionStatus.Success,
            gatewayRef: payload.Data.Reference ?? payload.Data.PaymentLinkId,
            rawResponse: rawResponse,
            verifiedAmount: payload.Data.Amount,
            verifiedCurrency: payload.Data.Currency,
            cancellationToken: cancellationToken,
            verifiedPaidAtUtc: ParsePaymentTime(payload.Data.TransactionDateTime));

        if (!completionResult.IsSuccess)
        {
            return Result.Failure<bool>(
                completionResult.ErrorCode ?? PaymentErrorCodes.PaymentCallbackInvalid,
                completionResult.ErrorMessage ?? "Payment completion failed.");
        }

        return Result.Success(true);
    }

    /// <summary>
    /// TM-231 plan C5 (spec §12.3 C4–C7): a payment into a provider's channel for a service booking. It is verified
    /// with the checksum key snapshotted on the attempt, so rotating the channel's credentials later does not break
    /// a link created before. Every rejection is audited and changes nothing.
    /// </summary>
    private async Task<Result<bool>> HandleServicePaymentAsync(long channelId, PayOsWebhookPayload payload,
        ServicePaymentAttempt attempt, DateTimeOffset receivedAtUtc, CancellationToken cancellationToken)
    {
        if (attempt.ChannelId != channelId || string.IsNullOrWhiteSpace(attempt.ChecksumKeyRef))
            return await RejectAsync(PaymentCallbackAudit.OperatorChannelMismatch);

        string checksumKey;
        try
        {
            checksumKey = credentialProtector.Unprotect(attempt.ChecksumKeyRef);
        }
        catch (Exception)
        {
            return Result.Failure<bool>(PaymentErrorCodes.PaymentCallbackInvalid, "Could not verify webhook signature.");
        }

        if (string.IsNullOrWhiteSpace(checksumKey)
            || !ProcessPayOsWebhookCommandHandler.VerifyPayOsSignature(payload.Data, payload.Signature, checksumKey))
            return await RejectAsync(PaymentCallbackAudit.InvalidSignature);
        if (payload.Data.Amount != attempt.AmountVnd)
            return await RejectAsync(PaymentCallbackAudit.AmountMismatch);
        if (!string.Equals(payload.Data.Currency, "VND", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(attempt.PaymentLinkId)
            || !string.Equals(attempt.PaymentLinkId, payload.Data.PaymentLinkId, StringComparison.Ordinal))
            return await RejectAsync(PaymentCallbackAudit.OperatorLinkMismatch);
        if (payload.Code != "00" || payload.Data.Code != "00")
            return await RejectAsync(PaymentCallbackAudit.OperatorNonSuccessCode);
        if (serviceCompletion is null) return Invalid("Service payments are not configured.");

        var completion = await serviceCompletion.CompleteAsync(new VerifiedServicePayment(
                payload.Data.OrderCode,
                attempt.AmountVnd,
                attempt.PaymentLinkId,
                // An empty bank reference would be refused by the attempt; the payment link is the stable fallback.
                string.IsNullOrWhiteSpace(payload.Data.Reference) ? attempt.PaymentLinkId : payload.Data.Reference.Trim(),
                ParsePaymentTime(payload.Data.TransactionDateTime) ?? receivedAtUtc),
            cancellationToken);
        return completion.Status is ServicePaymentCompletionStatus.Applied or ServicePaymentCompletionStatus.Replayed
            ? Result.Success(true)
            : await RejectAsync(PaymentCallbackAudit.OperatorLinkMismatch);

        async Task<Result<bool>> RejectAsync(string reason)
        {
            await PaymentCallbackAudit.RecordRejectionAsync(dbContext, transactionId: null, receivedAtUtc, reason, cancellationToken);
            return Invalid(reason);
        }
    }

    private static Result<bool> Invalid(string message) => Result.Failure<bool>(PaymentErrorCodes.PaymentCallbackInvalid, message);
    private static DateTimeOffset? ParsePaymentTime(string? value)
    {
        if (!DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var localTime))
            return null;

        return new DateTimeOffset(localTime, TimeSpan.FromHours(7)).ToUniversalTime();
    }
}