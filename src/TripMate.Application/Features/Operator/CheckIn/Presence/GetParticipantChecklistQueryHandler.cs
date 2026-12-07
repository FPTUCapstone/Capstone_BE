using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Bookings.Common;
using TripMate.Application.Features.Operator.CheckIn.Common;

namespace TripMate.Application.Features.Operator.CheckIn.Presence;

public sealed class GetParticipantChecklistQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService)
    : IRequestHandler<GetParticipantChecklistQuery, Result<IReadOnlyList<ParticipantPresenceDto>>>
{
    public async Task<Result<IReadOnlyList<ParticipantPresenceDto>>> Handle(
        GetParticipantChecklistQuery request,
        CancellationToken cancellationToken)
    {
        var access = await OperatorBookingAccess.ResolveOperatorIdAsync(
            dbContext, currentUserService, cancellationToken);
        if (access.IsFailure)
        {
            return Result.Failure<IReadOnlyList<ParticipantPresenceDto>>(access.ErrorCode!, access.ErrorMessage!);
        }

        var operatorId = access.Value;
        var code = request.TicketCode.Trim();

        var ticket = await (
            from t in dbContext.Tickets.AsNoTracking()
            where t.TicketCode == code
            join b in dbContext.Bookings.AsNoTracking() on t.BookingId equals b.Id
            select new { t.BookingId, OperatorUserId = b.TourSchedule.Tour.OperatorUserId }
        ).SingleOrDefaultAsync(cancellationToken);

        if (ticket is null)
        {
            return Result.Failure<IReadOnlyList<ParticipantPresenceDto>>(
                CheckInErrorCodes.TicketNotFound, "The ticket could not be found.");
        }

        if (ticket.OperatorUserId != operatorId)
        {
            return Result.Failure<IReadOnlyList<ParticipantPresenceDto>>(
                CheckInErrorCodes.ScheduleForbidden,
                "You do not have permission to view this booking's check-in checklist.");
        }

        var checklist = await ParticipantChecklist.BuildAsync(dbContext, ticket.BookingId, cancellationToken);
        return Result.Success<IReadOnlyList<ParticipantPresenceDto>>(checklist);
    }
}
