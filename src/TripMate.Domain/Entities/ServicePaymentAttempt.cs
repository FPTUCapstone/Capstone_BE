using System.Security.Cryptography;

using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>
/// TM-231 (spec §6, SB-06, SB-07): one payOS link paying a service booking into the provider's own channel.
/// Creating → Pending → Success, or closed as Cancelled/Expired (a closed link may still be paid remotely).
/// </summary>
public sealed class ServicePaymentAttempt : BaseEntity
{
    /// <summary>Order codes live in [7e15, 7e15 + 1e12), apart from commission (8e15) and tour codes.</summary>
    public const long OrderNamespace = 7_000_000_000_000_000;
    public const long NamespaceSize = 1_000_000_000_000;
    public const string Creating = "Creating", Pending = "Pending", Success = "Success", Cancelled = "Cancelled",
        Expired = "Expired";
    public const int PaymentLinkIdMaxLength = 100;
    public const int CheckoutUrlMaxLength = 2000;
    public const int GatewayReferenceMaxLength = 150;
    public const int ChecksumKeyRefMaxLength = 500;

    private ServicePaymentAttempt() { }

    public long ServiceBookingId { get; private set; }
    public long OrderCode { get; private set; }
    public PaymentGateway Gateway { get; private set; }
    public long AmountVnd { get; private set; }
    public string Status { get; private set; } = Creating;
    public string? PaymentLinkId { get; private set; }
    public string? CheckoutUrl { get; private set; }
    public string? GatewayReference { get; private set; }
    public long ChannelId { get; private set; }
    public int ChannelVersion { get; private set; }
    /// <summary>Snapshot of the channel's encrypted checksum-key reference, never the raw key.</summary>
    public string? ChecksumKeyRef { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }
    public DateTimeOffset ExpiresAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public static bool IsServiceOrderCode(long value) =>
        value >= OrderNamespace && value < OrderNamespace + NamespaceSize;

    /// <summary>
    /// Starts an attempt in <see cref="Creating"/> before the remote call, so a timeout can be reconciled (C3).
    /// PayOS attempts must snapshot the channel's encrypted checksum key (C4); Mock attempts have none.
    /// </summary>
    public static ServicePaymentAttempt Create(long serviceBookingId, PaymentGateway gateway, long amountVnd,
        long channelId, int channelVersion, string? checksumKeyRef, DateTimeOffset nowUtc, DateTimeOffset expiresAtUtc)
    {
        if (serviceBookingId <= 0) throw new ArgumentOutOfRangeException(nameof(serviceBookingId));
        if (amountVnd <= 0) throw new ArgumentOutOfRangeException(nameof(amountVnd));
        if (channelId <= 0) throw new ArgumentOutOfRangeException(nameof(channelId));
        if (channelVersion <= 0) throw new ArgumentOutOfRangeException(nameof(channelVersion));
        if (expiresAtUtc <= nowUtc) throw new ArgumentOutOfRangeException(nameof(expiresAtUtc));
        if (gateway is not (PaymentGateway.Mock or PaymentGateway.PayOS))
            throw new ArgumentOutOfRangeException(nameof(gateway));
        if (gateway == PaymentGateway.PayOS && string.IsNullOrWhiteSpace(checksumKeyRef))
            throw new ArgumentException("A payOS attempt needs the channel's checksum key snapshot.", nameof(checksumKeyRef));
        if (checksumKeyRef?.Length > ChecksumKeyRefMaxLength) throw new ArgumentException("Checksum key reference is too long.", nameof(checksumKeyRef));

        return new ServicePaymentAttempt
        {
            ServiceBookingId = serviceBookingId,
            OrderCode = NewOrderCode(),
            Gateway = gateway,
            AmountVnd = amountVnd,
            ChannelId = channelId,
            ChannelVersion = channelVersion,
            ChecksumKeyRef = checksumKeyRef,
            CreatedAtUtc = nowUtc.ToUniversalTime(),
            UpdatedAtUtc = nowUtc.ToUniversalTime(),
            ExpiresAtUtc = expiresAtUtc.ToUniversalTime(),
        };
    }

    /// <summary>C2: a link is reused while it is Pending and not past its own expiry.</summary>
    public bool IsReusable(DateTimeOffset nowUtc) => Status == Pending && nowUtc < ExpiresAtUtc;

    public void AttachLink(string paymentLinkId, string? checkoutUrl, DateTimeOffset nowUtc)
    {
        if (Status != Creating) throw new InvalidOperationException("The payment attempt is not awaiting a link.");
        if (string.IsNullOrWhiteSpace(paymentLinkId) || paymentLinkId.Length > PaymentLinkIdMaxLength)
            throw new ArgumentException("Invalid payment link id.", nameof(paymentLinkId));
        if (checkoutUrl?.Length > CheckoutUrlMaxLength) throw new ArgumentException("Checkout URL is too long.", nameof(checkoutUrl));

        PaymentLinkId = paymentLinkId;
        CheckoutUrl = checkoutUrl;
        Status = Pending;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
    }

    /// <summary>The link's own lifetime ended. A <see cref="Creating"/> attempt is reconciled with <see cref="Cancel"/> instead.</summary>
    public void Expire(DateTimeOffset nowUtc)
    {
        if (Status == Expired) return;
        if (Status != Pending) throw new InvalidOperationException("Only a pending payment link can expire.");
        Status = Expired;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
    }

    /// <summary>Closes an open attempt locally (C2 replace, C3 reconcile, cancellation). Closed attempts are left as they are.</summary>
    public void Cancel(DateTimeOffset nowUtc)
    {
        if (Status == Success) throw new InvalidOperationException("A successful payment cannot be cancelled.");
        if (Status is Cancelled or Expired) return;
        Status = Cancelled;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
    }

    /// <summary>
    /// Records a verified payment. A link closed locally can still be paid remotely, so Expired/Cancelled also complete
    /// (C9–C11). Returns false for a replay with the same reference (C7).
    /// </summary>
    public bool Complete(string gatewayReference, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(gatewayReference) || gatewayReference.Length > GatewayReferenceMaxLength)
            throw new ArgumentException("Invalid payment reference.", nameof(gatewayReference));
        if (Status == Success)
            return GatewayReference == gatewayReference
                ? false
                : throw new InvalidOperationException("The payment attempt already succeeded with another reference.");
        if (Status == Creating) throw new InvalidOperationException("The payment attempt has no payment link.");

        GatewayReference = gatewayReference;
        Status = Success;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
        return true;
    }

    private static long NewOrderCode()
    {
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        return OrderNamespace + (long)(BitConverter.ToUInt64(bytes) % (ulong)NamespaceSize);
    }
}