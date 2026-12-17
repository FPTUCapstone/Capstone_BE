using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1.Requests;

/// <param name="IdDocumentNumber">Omit (null) to keep the stored document number; empty string clears it.</param>
public sealed record UpdateBookingParticipantRequest(
    string? FullName,
    string? PhoneNumber,
    string? Email,
    BookingIdDocumentType? IdDocumentType,
    string? IdDocumentNumber,
    string? Nationality);
