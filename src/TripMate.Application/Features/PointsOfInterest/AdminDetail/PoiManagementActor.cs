using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.AdminDetail;

internal static class PoiManagementActor
{
    public static Task<bool> IsActiveStaffOrAdministratorAsync(
        IApplicationDbContext db,
        long userId,
        CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().AnyAsync(
            user => user.Id == userId
                && user.Status == AccountStatus.Active
                && (user.Role == UserRole.Administrator || user.Role == UserRole.Staff),
            cancellationToken);
}