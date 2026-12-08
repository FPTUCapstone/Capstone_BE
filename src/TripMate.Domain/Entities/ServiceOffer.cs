using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>
/// TM-231 (spec D4, SB-12, SB-13, P9): a provider's structured offer answering a hotel inquiry.
/// The lifecycle methods (create, withdraw, accept, expire) arrive with the offer slice (plan E).
/// </summary>
public sealed class ServiceOffer : BaseEntity
{
    public const string Open = "Open", Accepted = "Accepted", Expired = "Expired", Withdrawn = "Withdrawn";
    public const int NoteMaxLength = 1000;
    public static readonly TimeSpan Validity = TimeSpan.FromHours(24);

    private ServiceOffer() { }

    public long StayInquiryId { get; private set; }
    public long ServiceId { get; private set; }
    public long ProviderUserId { get; private set; }
    public DateTimeOffset StartAtUtc { get; private set; }
    public DateTimeOffset EndAtUtc { get; private set; }
    public int Quantity { get; private set; }
    public decimal TotalPrice { get; private set; }
    public string? Note { get; private set; }
    public string Status { get; private set; } = Open;
    public DateTimeOffset ExpiresAtUtc { get; private set; }
    public long? ServiceBookingId { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
}