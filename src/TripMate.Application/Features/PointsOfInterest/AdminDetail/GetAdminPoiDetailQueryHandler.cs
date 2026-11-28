using MediatR;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Management;

namespace TripMate.Application.Features.PointsOfInterest.AdminDetail;

public sealed class GetAdminPoiDetailQueryHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser)
    : IRequestHandler<GetAdminPoiDetailQuery, Result<AdminPoiDetailDto>>
{
    public async Task<Result<AdminPoiDetailDto>> Handle(
        GetAdminPoiDetailQuery request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUser.UserId;
        if (!actorId.HasValue
            || !await PoiManagementActor.IsActiveStaffOrAdministratorAsync(db, actorId.Value, cancellationToken))
        {
            return Result.Failure<AdminPoiDetailDto>(
                ManagedPoiErrors.AccessRequired, PoiDeactivationErrors.Msg126Message);
        }

        var detail = await AdminPoiDetailReader.ReadAsync(db, request.Id, cancellationToken);
        return detail is null
            ? Result.Failure<AdminPoiDetailDto>(PoiErrorCodes.NotFound, PoiErrorMessages.NotFound)
            : Result.Success(detail);
    }
}