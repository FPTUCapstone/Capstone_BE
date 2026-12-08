namespace TripMate.Domain.Entities;

public sealed class BookingContractAcceptance
{
    private BookingContractAcceptance() { }

    public long BookingId { get; private set; }
    public Booking Booking { get; private set; } = null!;
    public long ContractVersionId { get; private set; }
    public long AcceptedBy { get; private set; }
    public DateTimeOffset AcceptedAt { get; private set; }
    public string AcceptedBookingDetails { get; private set; } = null!;

    public static BookingContractAcceptance Create(
        Booking booking, long versionId, long travelerId, DateTimeOffset acceptedAt, string details) => new()
        {
            Booking = booking,
            ContractVersionId = versionId,
            AcceptedBy = travelerId,
            AcceptedAt = acceptedAt,
            AcceptedBookingDetails = details
        };
}