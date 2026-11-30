using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.OfflineSync.Common;

namespace TripMate.Application.Features.OfflineSync.Submit;

public sealed record SubmitOfflineSyncCommand(
    long SessionId,
    long TravelerUserId,
    Guid BatchId,
    string? DeviceId,
    IReadOnlyList<OfflineSyncRecordInput>? Records) : IRequest<Result<OfflineSyncResponse>>;