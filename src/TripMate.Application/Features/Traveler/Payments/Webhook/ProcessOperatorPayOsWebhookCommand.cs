using System.Globalization;
using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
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
    IDateTimeProvider? clock = null)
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

    private static Result<bool> Invalid(string message) => Result.Failure<bool>(PaymentErrorCodes.PaymentCallbackInvalid, message);
    private static DateTimeOffset? ParsePaymentTime(string? value)
    {
        if (!DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var localTime))
            return null;

        return new DateTimeOffset(localTime, TimeSpan.FromHours(7)).ToUniversalTime();
    }
}