using FluentValidation;

using TripMate.Domain.Entities;

namespace TripMate.Application.Features.OfflineSync.Submit;

/// <summary>
/// Request-shape rules only. The batch size limit is deliberately not here: the handler returns it as
/// <c>offline_sync.batch_too_large</c>, and a single bad record is a per-record rejection, not a 400.
/// </summary>
public sealed class SubmitOfflineSyncCommandValidator : AbstractValidator<SubmitOfflineSyncCommand>
{
    public SubmitOfflineSyncCommandValidator()
    {
        RuleFor(command => command.SessionId).GreaterThan(0);
        RuleFor(command => command.TravelerUserId).GreaterThan(0);
        RuleFor(command => command.BatchId).NotEmpty();
        RuleFor(command => command.DeviceId).NotEmpty().MaximumLength(OfflineSyncBatch.DeviceIdMaxLength);
        RuleFor(command => command.Records).NotNull().NotEmpty();
    }
}