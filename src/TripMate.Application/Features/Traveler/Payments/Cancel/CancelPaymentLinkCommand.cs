using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Payments.Common;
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
    IPaymentGateway paymentGateway)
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
        // through an order TripMate has already treated as cancelled.
        // OperatorDirect links were created with the TO's own credentials and cannot
        // be cancelled via the platform gateway; they expire naturally after the
        // booking's payment window closes.
        if (pendingTransaction.Gateway == PaymentGateway.PayOS &&
            paymentGateway.Gateway == PaymentGateway.PayOS &&
            booking.PaymentFlow != PaymentFlow.OperatorDirect)
        {
            try
            {
                await paymentGateway.CancelPaymentLinkAsync(
                    new PaymentLinkCancellationRequest(
                        pendingTransaction.OrderCode,
                        pendingTransaction.PaymentLinkId,
                        "Traveler cancelled payment"),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException
                || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                return Result.Failure<bool>(
                    PaymentErrorCodes.PaymentGatewayUnavailable,
                    "The payment link could not be cancelled. Please try again.");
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
}