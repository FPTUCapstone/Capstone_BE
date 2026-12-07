using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>
/// Marks one named <see cref="BookingParticipant"/> as physically present at the departure gate,
/// stored in commerce.BookingParticipantCheckIns (UC-43 Option C). One row per participant: the
/// unique index on booking_participant_id structurally caps the present count at the booking's
/// registered headcount. Presence is operational state, not an audit trail; the single-use e-ticket
/// scan audit stays in CheckInLog/CheckInAuditJournal and is unaffected by this table.
/// </summary>
public sealed class BookingParticipantCheckIn : BaseEntity
{
    private BookingParticipantCheckIn()
    {
    }

    public long BookingParticipantId { get; private set; }

    public BookingParticipant BookingParticipant { get; private set; } = null!;

    public long BookingId { get; private set; }

    public Booking Booking { get; private set; } = null!;

    public long TicketId { get; private set; }

    public Ticket Ticket { get; private set; } = null!;

    public long CheckedInByUserId { get; private set; }

    public User CheckedInByUser { get; private set; } = null!;

    public DateTimeOffset CheckedInAtUtc { get; private set; }

    public static BookingParticipantCheckIn Create(
        long bookingParticipantId,
        long bookingId,
        long ticketId,
        long checkedInByUserId,
        DateTimeOffset checkedInAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bookingParticipantId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bookingId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticketId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(checkedInByUserId);

        return new BookingParticipantCheckIn
        {
            BookingParticipantId = bookingParticipantId,
            BookingId = bookingId,
            TicketId = ticketId,
            CheckedInByUserId = checkedInByUserId,
            CheckedInAtUtc = checkedInAtUtc.ToUniversalTime(),
        };
    }
}
