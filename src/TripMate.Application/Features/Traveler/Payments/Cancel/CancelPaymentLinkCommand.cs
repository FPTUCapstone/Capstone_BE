using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Payments.Cancel;

/// <summary>
/// Records that the traveler left the PayOS checkout through its cancel URL.
/// A cancellation ends only that payment attempt; the booking remains held until
/// its normal payment expiry so the traveler can create a replacement link.
/// </summary>
public record CancelPaymentLinkCommand(long BookingId) : IRequest<Result<bool>>;

public sealed class CancelPaymentLinkCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IPaymentCompletionProcessor completionProcessor,
    IPaymentGateway paymentGateway,
    IOperatorPaymentGatewayFactory operatorGatewayFactory,
    IPaymentCredentialProtector credentialProtector,
    PaymentOptions paymentOptions,
    ILogger<CancelPaymentLinkCommandHandler> logger)
    : IRequestHandler<CancelPaymentLinkCommand, Result<bool>>
{
    public async Task<Result<bool>> Handle(
        CancelPaymentLinkCommand request,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler))
        {
            return Result.Failure<bool>(PaymentErrorCodes.AccessDenied, "Traveler authorization is required.");
        }

        if (request.BookingId <= 0)
        {
            return Result.Failure<bool>(PaymentErrorCodes.PaymentNotFound, "The requested booking was not found.");
        }

        var booking = await dbContext.Bookings
            .FirstOrDefaultAsync(b => b.Id == request.BookingId, cancellationToken);

        if (booking is null || booking.TravelerUserId != travelerId)
        {
            return Result.Failure<bool>(PaymentErrorCodes.PaymentNotFound, "The requested booking was not found.");
        }

        var pendingTransaction = await dbContext.PaymentTransactions
            .Where(t => t.BookingId == booking.Id && t.Status == PaymentTransactionStatus.Pending)
            .OrderByDescending(t => t.Id)
            .FirstOrDefaultAsync(cancellationToken);

        // Idempotent: a retry after the cancellation has been recorded is harmless.
        if (pendingTransaction is null)
        {
            return Result.Success(false);
        }

        // A local cancellation alone leaves the VietQR/payment link payable.
        // Invalidate the gateway link first so the traveler cannot send money
        // through an order TripMate has already treated as cancelled. An OperatorDirect
        // link lives on the Tour Operator's own payOS account, so it must be cancelled through
        // that operator's own gateway, not the platform-wide one.
        if (pendingTransaction.Gateway == PaymentGateway.PayOS)
        {
            if (booking.PaymentFlow == PaymentFlow.OperatorDirect)
            {
                var operatorGatewayResult = await ResolveOperatorGatewayAsync(booking, cancellationToken);
                if (!operatorGatewayResult.IsSuccess)
                {
                    return Result.Failure<bool>(
                        operatorGatewayResult.ErrorCode!, operatorGatewayResult.ErrorMessage!);
                }

                var cancelResult = await TryCancelAsync(
                    operatorGatewayResult.Value, pendingTransaction, cancellationToken);
                if (!cancelResult.IsSuccess)
                {
                    return cancelResult;
                }
            }
            else if (paymentGateway.Gateway == PaymentGateway.PayOS)
            {
                var cancelResult = await TryCancelAsync(paymentGateway, pendingTransaction, cancellationToken);
                if (!cancelResult.IsSuccess)
                {
                    return cancelResult;
                }
            }
        }

        var completed = await completionProcessor.CompleteAsync(
            transactionId: pendingTransaction.Id,
            orderCode: null,
            outcome: PaymentTransactionStatus.Cancelled,
            gatewayRef: null,
            rawResponse: "Traveler cancelled the PayOS payment link.",
            verifiedAmount: null,
            verifiedCurrency: null,
            cancellationToken: cancellationToken);

        return completed.IsSuccess
            ? Result.Success(completed.Value.StatusChanged)
            : Result.Failure<bool>(
                completed.ErrorCode ?? PaymentErrorCodes.PaymentCallbackInvalid,
                completed.ErrorMessage ?? "Payment cancellation could not be recorded.");
    }

    private async Task<Result<bool>> TryCancelAsync(
        IPaymentGateway gateway, PaymentTransaction pendingTransaction, CancellationToken cancellationToken)
    {
        try
        {
            await gateway.CancelPaymentLinkAsync(
                new PaymentLinkCancellationRequest(
                    pendingTransaction.OrderCode,
                    pendingTransaction.PaymentLinkId,
                    "Traveler cancelled payment"),
                cancellationToken);
            return Result.Success(true);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException
            || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return Result.Failure<bool>(
                PaymentErrorCodes.PaymentGatewayUnavailable,
                "The payment link could not be cancelled. Please try again.");
        }
    }

    /// <summary>Resolves the Tour Operator's own payOS gateway for an OperatorDirect booking —
    /// same lookup/decryption CreateOrReusePaymentLinkCommandHandler.ResolveGatewayAsync uses,
    /// so a cancel actually reaches the gateway the link was created through. Fails closed
    /// (PaymentGatewayUnavailable) on any resolution/decryption failure, matching the
    /// platform-gateway path's own failure mode, rather than silently skipping the cancel.</summary>
    private async Task<Result<IPaymentGateway>> ResolveOperatorGatewayAsync(
        Booking booking, CancellationToken cancellationToken)
    {
        var operatorUserId = await dbContext.TourSchedules
            .Where(schedule => schedule.Id == booking.TourScheduleId)
            .Select(schedule => schedule.Tour.OperatorUserId)
            .FirstOrDefaultAsync(cancellationToken);

        var channel = await dbContext.OperatorPaymentChannels
            .FirstOrDefaultAsync(
                c => c.TourOperatorUserId == operatorUserId && c.Status == OperatorPaymentChannel.StatusReady,
                cancellationToken);
        if (channel is null)
        {
            return Result.Failure<IPaymentGateway>(
                PaymentErrorCodes.PaymentGatewayUnavailable,
                "The payment link could not be cancelled. Please try again.");
        }

        try
        {
            var snapshot = new OperatorChannelSnapshot(
                credentialProtector.Unprotect(channel.ClientIdRef!),
                credentialProtector.Unprotect(channel.ApiKeyRef!),
                credentialProtector.Unprotect(channel.ChecksumKeyRef!),
                ReturnUrl: paymentOptions.PayOs.ReturnUrl,
                CancelUrl: paymentOptions.PayOs.CancelUrl);
            return Result.Success(operatorGatewayFactory.Create(snapshot));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to decrypt credentials for operator channel {ChannelId}", channel.Id);
            return Result.Failure<IPaymentGateway>(
                PaymentErrorCodes.PaymentGatewayUnavailable,
                "The payment link could not be cancelled. Please try again.");
        }
    }
}