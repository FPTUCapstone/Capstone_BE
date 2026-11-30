using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.OfflineSync.Common;

namespace TripMate.Application.Features.OfflineSync.Conflicts;

public sealed record ListOfflineSyncConflictsQuery(
    long SessionId,
    long TravelerUserId,
    bool IncludeAcknowledged) : IRequest<Result<IReadOnlyList<OfflineSyncConflictEntry>>>;