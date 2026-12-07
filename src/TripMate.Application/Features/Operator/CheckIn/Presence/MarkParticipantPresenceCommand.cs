using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.CheckIn.Common;

namespace TripMate.Application.Features.Operator.CheckIn.Presence;

/// <summary>
/// UC-43 Option C: marks or unmarks one named <see cref="TripMate.Domain.Entities.BookingParticipant"/>
/// as physically present, after the booking's single e-ticket has already been scanned. Never issues
/// a new QR code and never changes the ticket's single-use state.
/// </summary>
public sealed record MarkParticipantPresenceCommand(
    long BookingParticipantId,
    bool Present) : IRequest<Result<IReadOnlyList<ParticipantPresenceDto>>>;
