using FluentValidation;

namespace TripMate.Application.Features.OfflineSync.Conflicts;

public sealed class AcknowledgeOfflineSyncConflictCommandValidator : AbstractValidator<AcknowledgeOfflineSyncConflictCommand>
{
    public AcknowledgeOfflineSyncConflictCommandValidator()
    {
        RuleFor(command => command.SessionId).GreaterThan(0);
        RuleFor(command => command.ConflictId).GreaterThan(0);
        RuleFor(command => command.TravelerUserId).GreaterThan(0);
    }
}