using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>
/// Source of payment-attempt history for payment.PaymentTransactions.
/// UC-28: An authenticated Traveler pays an eligible Booking via Mock or PayOS.
/// </summary>
public class PaymentTransaction : BaseEntity
{
    public const string DefaultCurrency = "VND";
    public const string TypePayment = "Payment";
    public const string TypeRefund = "Refund";

    private PaymentTransaction()
    {
    }

    public long BookingId { get; private set; }
    public long? RefundId { get; private set; }

    public Booking Booking { get; private set; } = null!;

    public PaymentGateway Gateway { get; private set; }

    public string? GatewayTransactionRef { get; private set; }

    public decimal Amount { get; private set; }

    public string Currency { get; private set; } = DefaultCurrency;

    public string TransactionType { get; private set; } = TypePayment;

    public PaymentInstallmentType InstallmentType { get; private set; } = PaymentInstallmentType.Full;

    public PaymentTransactionStatus Status { get; private set; }

    public long OrderCode { get; private set; }

    public long? OperatorChannelId { get; private set; }
    public int? OperatorChannelVersion { get; private set; }
    /// <summary>Encrypted original webhook key; never include in public payment DTOs.</summary>
    public string? OperatorChecksumKeyRef { get; private set; }

    public void BindOperatorChannel(long channelId, int channelVersion, string protectedChecksumKey)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channelId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channelVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedChecksumKey);
        if (Status != PaymentTransactionStatus.Pending || OperatorChannelId.HasValue)
            throw new InvalidOperationException("A payment channel binding is immutable.");
        if (protectedChecksumKey.Length > OperatorPaymentChannel.ChecksumKeyRefMaxLength)
            throw new ArgumentOutOfRangeException(nameof(protectedChecksumKey));
        OperatorChannelId = channelId;
        OperatorChannelVersion = channelVersion;
        OperatorChecksumKeyRef = protectedChecksumKey;
    }

    public string? PaymentLinkId { get; private set; }

    public string? CheckoutUrl { get; private set; }

    public string? QrCode { get; private set; }

    public DateTimeOffset? ExpiresAtUtc { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    /// <summary>Immutable accounting timestamp and rate captured when the gateway payment succeeds.</summary>
    public DateTimeOffset? SucceededAtUtc { get; private set; }

    public decimal? CommissionRateApplied { get; private set; }

    public string? RawResponse { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public static PaymentTransaction Create(
        long bookingId,
        PaymentGateway gateway,
        decimal amount,
        long orderCode,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? expiresAtUtc = null,
        string? checkoutUrl = null,
        string? paymentLinkId = null,
        string? qrCode = null,
        string currency = DefaultCurrency,
        PaymentInstallmentType installmentType = PaymentInstallmentType.Full)
    {
        if (bookingId <= 0) throw new ArgumentOutOfRangeException(nameof(bookingId));
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
        if (orderCode <= 0) throw new ArgumentOutOfRangeException(nameof(orderCode));

        return new PaymentTransaction
        {
            BookingId = bookingId,
            Gateway = gateway,
            Amount = amount,
            Currency = string.IsNullOrWhiteSpace(currency) ? DefaultCurrency : currency.Trim().ToUpperInvariant(),
            TransactionType = TypePayment,
            InstallmentType = installmentType,
            Status = PaymentTransactionStatus.Pending,
            OrderCode = orderCode,
            PaymentLinkId = paymentLinkId?.Trim(),
            CheckoutUrl = checkoutUrl?.Trim(),
            QrCode = qrCode?.Trim(),
            ExpiresAtUtc = expiresAtUtc?.ToUniversalTime(),
            CreatedAtUtc = createdAtUtc.ToUniversalTime(),
        };
    }

    public static PaymentTransaction CreateRefund(long bookingId, long refundId, PaymentGateway gateway,
        decimal amount, DateTimeOffset createdAtUtc, string currency = DefaultCurrency)
    {
        if (bookingId <= 0 || refundId <= 0 || amount <= 0)
            throw new ArgumentOutOfRangeException(nameof(amount));

        return new PaymentTransaction
        {
            BookingId = bookingId,
            RefundId = refundId,
            Gateway = gateway,
            Amount = amount,
            Currency = string.IsNullOrWhiteSpace(currency) ? DefaultCurrency : currency.Trim().ToUpperInvariant(),
            TransactionType = TypeRefund,
            Status = PaymentTransactionStatus.Pending,
            // Refunds are gateway-initiated server operations, not checkout orders. 0 keeps
            // them outside the payment-link order-code unique index.
            OrderCode = 0,
            CreatedAtUtc = createdAtUtc.ToUniversalTime(),
        };
    }

    public void UpdateCheckoutDetails(
        string? paymentLinkId,
        string? checkoutUrl,
        string? qrCode,
        DateTimeOffset? expiresAtUtc)
    {
        PaymentLinkId = paymentLinkId?.Trim();
        CheckoutUrl = checkoutUrl?.Trim();
        QrCode = qrCode?.Trim();
        ExpiresAtUtc = expiresAtUtc?.ToUniversalTime();
    }

    public bool MarkSuccess(string? gatewayRef, string? rawResponse, DateTimeOffset nowUtc, decimal commissionRateApplied)
    {
        if (Status != PaymentTransactionStatus.Pending)
            return false;

        Status = PaymentTransactionStatus.Success;
        SucceededAtUtc = nowUtc.ToUniversalTime();
        CommissionRateApplied = commissionRateApplied;
        if (!string.IsNullOrWhiteSpace(gatewayRef))
            GatewayTransactionRef = gatewayRef.Trim();
        if (!string.IsNullOrWhiteSpace(rawResponse))
            RawResponse = rawResponse;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
        return true;
    }

    /// <summary>
    /// Keeps evidence of a late gateway notification without reopening a terminal transaction.
    /// A payment reported after cancellation or expiry must be reconciled/refunded separately.
    /// </summary>
    public void RecordLateGatewayNotification(string? gatewayRef, string? rawResponse, DateTimeOffset nowUtc)
    {
        if (!string.IsNullOrWhiteSpace(gatewayRef))
            GatewayTransactionRef = gatewayRef.Trim();
        if (!string.IsNullOrWhiteSpace(rawResponse))
            RawResponse = rawResponse;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
    }

    public bool MarkCancelled(string? rawResponse, DateTimeOffset nowUtc)
    {
        if (Status != PaymentTransactionStatus.Pending)
            return false;

        Status = PaymentTransactionStatus.Cancelled;
        if (!string.IsNullOrWhiteSpace(rawResponse))
            RawResponse = rawResponse;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
        return true;
    }

    public bool MarkExpired(string? rawResponse, DateTimeOffset nowUtc)
    {
        if (Status != PaymentTransactionStatus.Pending)
            return false;

        Status = PaymentTransactionStatus.Expired;
        if (!string.IsNullOrWhiteSpace(rawResponse))
            RawResponse = rawResponse;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
        return true;
    }

    public bool MarkFailed(string? rawResponse, DateTimeOffset nowUtc)
    {
        if (Status != PaymentTransactionStatus.Pending)
            return false;

        Status = PaymentTransactionStatus.Failed;
        if (!string.IsNullOrWhiteSpace(rawResponse))
            RawResponse = rawResponse;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
        return true;
    }
}