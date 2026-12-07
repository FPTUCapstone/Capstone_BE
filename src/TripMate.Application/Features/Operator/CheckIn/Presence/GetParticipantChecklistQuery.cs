using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.CheckIn.Common;

namespace TripMate.Application.Features.Operator.CheckIn.Presence;

/// <summary>
/// Re-opens a scanned ticket's presence checklist (UC-43 Option C) without requiring another scan.
/// </summary>
public sealed record GetParticipantChecklistQuery(string TicketCode)
    : IRequest<Result<IReadOnlyList<ParticipantPresenceDto>>>;
