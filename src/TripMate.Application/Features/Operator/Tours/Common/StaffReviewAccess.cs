using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.Common;

/// <summary>
/// A JWT role claim is a point-in-time snapshot; it does not reflect a Staff account locked after
/// the token was issued. Review decisions (TM-82/TM-106 finding A-14) must re-check the account's
/// current status against the database before committing an approval or rejection.
/// </summary>
public static class StaffReviewAccess
{
    public static Task<bool> IsActiveStaffAsync(IApplicationDbContext db, ICurrentUserService user, CancellationToken ct) =>
        user.UserId.HasValue && user.Role == nameof(UserRole.Staff)
            ? db.Users.AsNoTracking().AnyAsync(account => account.Id == user.UserId.Value
                && account.Role == UserRole.Staff && account.Status == AccountStatus.Active, ct)
            : Task.FromResult(false);
}