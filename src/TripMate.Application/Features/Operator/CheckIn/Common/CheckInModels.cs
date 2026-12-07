namespace TripMate.Application.Features.Operator.CheckIn.Common;

/// <summary>
/// Dynamic participant aggregation progress for a tour departure (D1).
/// </summary>
public sealed record DepartureProgressDto(
    long ScheduleId,
    string TourTitle,
    DateTimeOffset StartAtUtc,
    DateTimeOffset EndAtUtc,
    string? MeetingPoint,
    int CheckedInParticipants,
    int TotalEligibleParticipants,
    int WaitingParticipants);

/// <summary>
/// One named <see cref="TripMate.Domain.Entities.BookingParticipant"/> on a booking's presence checklist
/// (UC-43 Option C, post-scan). IsPresent reflects commerce.BookingParticipantCheckIns, never the ticket's
/// single-use scan state.
/// </summary>
public sealed record ParticipantPresenceDto(
    long BookingParticipantId,
    string FullName,
    bool IsPresent);

/// <summary>
/// Result of a successful check-in operation.
/// </summary>
public sealed record CheckInResultDto(
    string TicketCode,
    string BookingCode,
    string PassengerName,
    int ParticipantCount,
    DateTimeOffset CheckedInAtUtc,
    DepartureProgressDto Departure,
    IReadOnlyList<ParticipantPresenceDto> Participants);

/// <summary>
/// Overview of a departure schedule for operator selection on Screen #88.
/// </summary>
public sealed record OperatorDepartureSummaryDto(
    long ScheduleId,
    long TourId,
    string TourTitle,
    DateTimeOffset StartAtUtc,
    DateTimeOffset EndAtUtc,
    string? MeetingPoint,
    string Status,
    int CheckedInParticipants,
    int TotalEligibleParticipants,
    int WaitingParticipants);