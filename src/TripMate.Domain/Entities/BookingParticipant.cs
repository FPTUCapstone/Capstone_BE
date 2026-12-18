using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>
/// Named ticket-holder for a booking, stored in commerce.BookingParticipants.
/// id_document_number is PII (BR-33) and must be encrypted before persistence by the
/// application layer; this entity holds whatever ciphertext/plaintext it is given.
/// </summary>
public class BookingParticipant : BaseEntity
{
    public const int FullNameMaxLength = 150;
    public const int PhoneNumberMaxLength = 20;
    public const int EmailMaxLength = 256;
    /// <summary>Maximum clear-text document number accepted from the API.</summary>
    public const int IdDocumentNumberMaxLength = 50;

    /// <summary>
    /// Maximum persisted Data Protection ciphertext length. This is deliberately distinct from
    /// <see cref="IdDocumentNumberMaxLength"/> because protected values are substantially longer
    /// than their clear-text input.
    /// </summary>
    public const int IdDocumentNumberCiphertextMaxLength = 512;
    public const int NationalityLength = 3;

    private BookingParticipant()
    {
    }

    public long BookingId { get; private set; }

    public Booking Booking { get; private set; } = null!;

    public string FullName { get; private set; } = string.Empty;

    public ParticipantType ParticipantType { get; private set; }

    public string? PhoneNumber { get; private set; }

    public string? Email { get; private set; }

    public BookingIdDocumentType? IdDocumentType { get; private set; }

    public string? IdDocumentNumber { get; private set; }

    public string? Nationality { get; private set; }

    /// <summary>Effective list price of this seat when booked (BR-158 share basis). Null on legacy rows.</summary>
    public decimal? ListPrice { get; private set; }

    /// <summary>Set when this participant alone was cancelled from a group booking (BR-158).</summary>
    public DateTimeOffset? CancelledAtUtc { get; private set; }

    /// <summary>The part of the booking PaidAmount that belonged to this cancelled participant.</summary>
    public decimal? CancelledPaidShare { get; private set; }

    public long? CancellationOperationId { get; private set; }

    public bool IsCancelled => CancelledAtUtc.HasValue;

    public static BookingParticipant Create(string fullName, ParticipantType participantType,
        string? phoneNumber, string? email, BookingIdDocumentType? idDocumentType,
        string? idDocumentNumber, string? nationality)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);
        var normalizedName = fullName.Trim();
        if (normalizedName.Length > FullNameMaxLength)
            throw new ArgumentOutOfRangeException(nameof(fullName));
        if (!Enum.IsDefined(participantType))
            throw new ArgumentOutOfRangeException(nameof(participantType));

        var normalizedPhone = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim();
        if (normalizedPhone?.Length > PhoneNumberMaxLength)
            throw new ArgumentOutOfRangeException(nameof(phoneNumber));

        var normalizedEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        if (normalizedEmail?.Length > EmailMaxLength)
            throw new ArgumentOutOfRangeException(nameof(email));

        var normalizedDocumentNumber = string.IsNullOrWhiteSpace(idDocumentNumber) ? null : idDocumentNumber.Trim();
        if (normalizedDocumentNumber?.Length > IdDocumentNumberCiphertextMaxLength)
            throw new ArgumentOutOfRangeException(nameof(idDocumentNumber));

        var normalizedNationality = string.IsNullOrWhiteSpace(nationality) ? null : nationality.Trim().ToUpperInvariant();
        if (normalizedNationality is not null && normalizedNationality.Length != NationalityLength)
            throw new ArgumentOutOfRangeException(nameof(nationality));

        return new BookingParticipant
        {
            FullName = normalizedName,
            ParticipantType = participantType,
            PhoneNumber = normalizedPhone,
            Email = normalizedEmail,
            IdDocumentType = idDocumentType,
            IdDocumentNumber = normalizedDocumentNumber,
            Nationality = normalizedNationality,
        };
    }

    public void SetListPrice(decimal listPrice)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(listPrice);
        ListPrice = listPrice;
    }

    /// <summary>
    /// Updates the traveller details of an active participant (name typo, new phone, document).
    /// The document number must already be protected by the caller (BR-33).
    /// </summary>
    public void UpdateDetails(string fullName, string? phoneNumber, string? email,
        BookingIdDocumentType? idDocumentType, string? protectedIdDocumentNumber, bool replaceDocumentNumber,
        string? nationality)
    {
        if (IsCancelled)
            throw new InvalidOperationException("A cancelled participant cannot be edited.");
        var updated = Create(fullName, ParticipantType, phoneNumber, email, idDocumentType,
            replaceDocumentNumber ? protectedIdDocumentNumber : IdDocumentNumber, nationality);
        FullName = updated.FullName;
        PhoneNumber = updated.PhoneNumber;
        Email = updated.Email;
        IdDocumentType = updated.IdDocumentType;
        IdDocumentNumber = updated.IdDocumentNumber;
        Nationality = updated.Nationality;
    }

    internal void MarkCancelled(DateTimeOffset cancelledAtUtc, decimal paidShare, long operationId)
    {
        if (IsCancelled)
            throw new InvalidOperationException("The participant is already cancelled.");
        ArgumentOutOfRangeException.ThrowIfNegative(paidShare);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(operationId);
        CancelledAtUtc = cancelledAtUtc.ToUniversalTime();
        CancelledPaidShare = paidShare;
        CancellationOperationId = operationId;
    }

    internal void AttachTo(Booking booking)
    {
        Booking = booking ?? throw new ArgumentNullException(nameof(booking));
    }
}