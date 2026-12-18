using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Bookings.Common;
using TripMate.Application.Features.Operator.CheckIn.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.CheckIn.Presence;

/// <summary>
/// UC-43 Option C handler: toggles one participant's presence after the booking's ticket has been
/// scanned (<see cref="TicketStatus.Used"/>). Idempotent on both directions; a duplicate "present"
/// mark never inserts a second row (unique index on booking_participant_id), so the ticked count can
/// never exceed the booking's registered participant count.
/// </summary>
public sealed class MarkParticipantPresenceCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider clock)
    : IRequestHandler<MarkParticipantPresenceCommand, Result<IReadOnlyList<ParticipantPresenceDto>>>
{
    public async Task<Result<IReadOnlyList<ParticipantPresenceDto>>> Handle(
        MarkParticipantPresenceCommand request,
        CancellationToken cancellationToken)
    {
        var access = await OperatorBookingAccess.ResolveOperatorIdAsync(
            dbContext, currentUserService, cancellationToken);
        if (access.IsFailure)
        {
            return Result.Failure<IReadOnlyList<ParticipantPresenceDto>>(access.ErrorCode!, access.ErrorMessage!);
        }

        var operatorId = access.Value;

        var participant = await (
            from p in dbContext.BookingParticipants.AsNoTracking()
            where p.Id == request.BookingParticipantId && p.CancelledAtUtc == null
            join b in dbContext.Bookings.AsNoTracking() on p.BookingId equals b.Id
            join tk in dbContext.Tickets.AsNoTracking() on b.Id equals tk.BookingId into ticketJoin
            from tk in ticketJoin.DefaultIfEmpty()
            select new
            {
                p.Id,
                p.BookingId,
                TicketId = (long?)tk.Id,
                TicketStatus = (TicketStatus?)tk.Status,
                OperatorUserId = b.TourSchedule.Tour.OperatorUserId,
            }
        ).SingleOrDefaultAsync(cancellationToken);

        if (participant is null)
        {
            return Result.Failure<IReadOnlyList<ParticipantPresenceDto>>(
                CheckInErrorCodes.ParticipantNotFound, "The booking participant could not be found.");
        }

        if (participant.OperatorUserId != operatorId)
        {
            return Result.Failure<IReadOnlyList<ParticipantPresenceDto>>(
                CheckInErrorCodes.ScheduleForbidden,
                "You do not have permission to manage check-in for this booking.");
        }

        if (participant.TicketId is null || participant.TicketStatus != TicketStatus.Used)
        {
            return Result.Failure<IReadOnlyList<ParticipantPresenceDto>>(
                CheckInErrorCodes.TicketNotScanned,
                "Scan the e-ticket before confirming individual travelers.");
        }

        var existing = await dbContext.BookingParticipantCheckIns
            .SingleOrDefaultAsync(c => c.BookingParticipantId == request.BookingParticipantId, cancellationToken);

        if (request.Present)
        {
            if (existing is null)
            {
                dbContext.BookingParticipantCheckIns.Add(BookingParticipantCheckIn.Create(
                    participant.Id,
                    participant.BookingId,
                    participant.TicketId.Value,
                    operatorId,
                    clock.UtcNow));

                try
                {
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException)
                {
                    // Lost a race with another tap on the same participant; the row now exists either
                    // way, which is the idempotent outcome this command promises.
                }
            }
        }
        else if (existing is not null)
        {
            dbContext.BookingParticipantCheckIns.Remove(existing);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var checklist = await ParticipantChecklist.BuildAsync(dbContext, participant.BookingId, cancellationToken);
        return Result.Success<IReadOnlyList<ParticipantPresenceDto>>(checklist);
    }
}