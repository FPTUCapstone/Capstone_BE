using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>
/// TM-231 (spec D4, SB-12, SB-13, P9): a provider's structured offer answering a hotel inquiry.
/// An offer stays <see cref="Open"/> for <see cref="Validity"/>; it is then accepted by the traveler, withdrawn by the
/// provider (or replaced by a newer offer) or expired. Accepting it creates the booking (see
/// <see cref="ServiceBooking.CreateFromOffer"/>).
/// </summary>
public sealed class ServiceOffer : BaseEntity
{
    public const string Open = "Open", Accepted = "Accepted", Expired = "Expired", Withdrawn = "Withdrawn";
    public const int NoteMaxLength = 1000;
    public static readonly TimeSpan Validity = TimeSpan.FromHours(24);

    private ServiceOffer() { }

    /// <summary>Spec §12.5 E1: price is an integer VND amount in (0, <see cref="ServiceBooking.MaximumAmount"/>].</summary>
    public static ServiceOffer Create(long stayInquiryId, long serviceId, long providerUserId,
        DateTimeOffset startAtUtc, DateTimeOffset endAtUtc, int quantity, decimal totalPrice, string? note,
        DateTimeOffset nowUtc)
    {
        var text = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (stayInquiryId <= 0 || serviceId <= 0 || providerUserId <= 0 || quantity <= 0
            || endAtUtc <= startAtUtc || totalPrice <= 0 || totalPrice > ServiceBooking.MaximumAmount
            || decimal.Truncate(totalPrice) != totalPrice || text?.Length > NoteMaxLength)
            throw new ArgumentException("The service offer is invalid.");

        var now = nowUtc.ToUniversalTime();
        return new ServiceOffer
        {
            StayInquiryId = stayInquiryId,
            ServiceId = serviceId,
            ProviderUserId = providerUserId,
            StartAtUtc = startAtUtc.ToUniversalTime(),
            EndAtUtc = endAtUtc.ToUniversalTime(),
            Quantity = quantity,
            TotalPrice = totalPrice,
            Note = text,
            ExpiresAtUtc = now + Validity,
            CreatedAtUtc = now,
        };
    }

    /// <summary>Open and not past its expiry instant (§12.5 E3: at exactly <see cref="ExpiresAtUtc"/> it is expired).</summary>
    public bool IsOpenAt(DateTimeOffset nowUtc) => Status == Open && nowUtc.ToUniversalTime() < ExpiresAtUtc;

    public bool TryAccept(long serviceBookingId, DateTimeOffset nowUtc)
    {
        if (serviceBookingId <= 0) throw new ArgumentOutOfRangeException(nameof(serviceBookingId));
        if (!IsOpenAt(nowUtc)) return false;
        Status = Accepted;
        ServiceBookingId = serviceBookingId;
        return true;
    }

    public bool TryWithdraw(DateTimeOffset nowUtc)
    {
        if (!IsOpenAt(nowUtc)) return false;
        Status = Withdrawn;
        return true;
    }

    /// <summary>§12.5 E5: the expiry job and a late accept/withdraw both move an overdue open offer here, once.</summary>
    public bool TryExpire(DateTimeOffset nowUtc)
    {
        if (Status != Open || nowUtc.ToUniversalTime() < ExpiresAtUtc) return false;
        Status = Expired;
        return true;
    }

    /// <summary>§12.5 E3: an offer that can no longer be turned into a booking (arrival passed, payment window too short).</summary>
    public bool TryExpireNow()
    {
        if (Status != Open) return false;
        Status = Expired;
        return true;
    }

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