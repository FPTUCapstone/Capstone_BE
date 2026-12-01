using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.OfflineSync.Conflicts;

public sealed record AcknowledgeOfflineSyncConflictCommand(
    long SessionId,
    long ConflictId,
    long TravelerUserId) : IRequest<Result>;