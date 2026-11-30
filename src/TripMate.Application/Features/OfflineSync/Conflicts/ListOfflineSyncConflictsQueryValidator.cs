using FluentValidation;

namespace TripMate.Application.Features.OfflineSync.Conflicts;

public sealed class ListOfflineSyncConflictsQueryValidator : AbstractValidator<ListOfflineSyncConflictsQuery>
{
    public ListOfflineSyncConflictsQueryValidator()
    {
        RuleFor(query => query.SessionId).GreaterThan(0);
        RuleFor(query => query.TravelerUserId).GreaterThan(0);
    }
}