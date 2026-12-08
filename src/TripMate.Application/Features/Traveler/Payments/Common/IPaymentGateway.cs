using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Payments.Common;

public record PaymentLinkRequest(
    long BookingId,
    long OrderCode,
    decimal Amount,
    string Currency,
    string Description,
    DateTimeOffset? ExpiresAtUtc,
    string? ReturnUrl = null,
    string? CancelUrl = null);

public record PaymentLinkResult(
    string PaymentLinkId,
    string CheckoutUrl,
    DateTimeOffset? ExpiresAtUtc,
    string? QrCode = null);

/// <summary>
/// TM-231 C0/C15: a remote order as the gateway reports it. "Paid" is decided from the amounts, because payOS documents
/// only some of its status texts.
/// </summary>
public sealed record PaymentLinkStatus(
    long OrderCode,
    long Amount,
    long AmountPaid,
    string? Status,
    string? PaymentLinkId,
    string? Reference,
    DateTimeOffset? PaidAtUtc)
{
    public bool IsPaid => Amount > 0 && AmountPaid >= Amount;
}

public record PaymentLinkCancellationRequest(
    long OrderCode,
    string? PaymentLinkId,
    string Reason);

public record RefundSubmissionRequest(
    long RefundId,
    long BookingId,
    decimal Amount,
    string Currency,
    string? OriginalGatewayTransactionReference,
    string? Reason,
    string IdempotencyKey);

public record RefundSubmissionResult(
    bool IsAccepted,
    string? GatewayReference = null,
    string? FailureCode = null,
    string? FailureMessage = null,
    bool IsRetryable = true,
    bool RequiresManualReview = false);

/// <summary>
/// Resolves the gateway which accepted the original payment. Refunds must never be
/// sent through whichever provider happens to be configured for new checkouts today.
/// </summary>
public interface IRefundPaymentGatewayResolver
{
    IPaymentGateway? Resolve(PaymentGateway gateway);
}

public interface IPaymentGateway
{
    PaymentGateway Gateway { get; }

    Task<PaymentLinkResult> CreatePaymentLinkAsync(
        PaymentLinkRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Invalidates a gateway payment link. Gateways without a remote link (for
    /// example Mock) may intentionally complete this operation without work.
    /// </summary>
    Task CancelPaymentLinkAsync(
        PaymentLinkCancellationRequest request,
        CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// TM-231 C15: server-side status of a remote order by its order code; null when the gateway does not know it
    /// or cannot be queried.
    /// </summary>
    Task<PaymentLinkStatus?> GetPaymentLinkStatusAsync(long orderCode, CancellationToken cancellationToken) =>
        Task.FromResult<PaymentLinkStatus?>(null);

    /// <summary>Reconciles a stale commission attempt before safely replacing its remote order.</summary>
    Task CancelCommissionPaymentLinkAsync(
        PaymentLinkCancellationRequest request,
        CancellationToken cancellationToken) => CancelPaymentLinkAsync(request, cancellationToken);

    /// <summary>Submits a server-owned refund to the channel that took the original payment.</summary>
    Task<RefundSubmissionResult> SubmitRefundAsync(
        RefundSubmissionRequest request,
        CancellationToken cancellationToken) => Task.FromResult(new RefundSubmissionResult(
            false, FailureCode: "payment.refund.unsupported",
            FailureMessage: "This payment gateway does not support automatic refunds.", IsRetryable: false));
}