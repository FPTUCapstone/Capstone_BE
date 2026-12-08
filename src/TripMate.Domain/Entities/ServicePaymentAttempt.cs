using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>
/// TM-231 (spec §6, SB-06, SB-07): one payOS link paying a service booking into the provider's own channel.
/// The lifecycle methods (create, attach link, complete, expire) arrive with the payment slice (plan C).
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
}