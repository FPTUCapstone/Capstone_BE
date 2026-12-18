using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;

namespace TripMate.Application.Features.Operator.CheckIn.Common;

/// <summary>
/// Builds a booking's presence checklist (UC-43 Option C): every named <see
/// cref="TripMate.Domain.Entities.BookingParticipant"/> row, with IsPresent reflecting
/// commerce.BookingParticipantCheckIns rather than the ticket's single-use scan state.
/// </summary>
public static class ParticipantChecklist
{
    public static Task<List<ParticipantPresenceDto>> BuildAsync(
        IApplicationDbContext dbContext,
        long bookingId,
        CancellationToken cancellationToken) =>
        (
            from p in dbContext.BookingParticipants.AsNoTracking()
            where p.BookingId == bookingId && p.CancelledAtUtc == null
            orderby p.Id
            select new ParticipantPresenceDto(
                p.Id,
                p.FullName,
                dbContext.BookingParticipantCheckIns.Any(c => c.BookingParticipantId == p.Id))
        ).ToListAsync(cancellationToken);
}