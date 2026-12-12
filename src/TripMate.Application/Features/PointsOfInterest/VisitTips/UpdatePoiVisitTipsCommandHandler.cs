using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.AdminDetail;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.VisitTips;

public sealed class UpdatePoiVisitTipsCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<UpdatePoiVisitTipsCommand, Result<AdminPoiDetailDto>>
{
    public const string VisitTipsField = "visitTips";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result<AdminPoiDetailDto>> Handle(
        UpdatePoiVisitTipsCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.UserId;
        if (!actorId.HasValue
            || !await PoiManagementActor.IsActiveStaffOrAdministratorAsync(dbContext, actorId.Value, cancellationToken))
        {
            return Result.Failure<AdminPoiDetailDto>(
                ManagedPoiErrors.AccessRequired, PoiDeactivationErrors.Msg126Message);
        }

        var poi = await dbContext.PointsOfInterest
            .FirstOrDefaultAsync(p => p.Id == request.PoiId, cancellationToken);
        if (poi is null)
        {
            return Result.Failure<AdminPoiDetailDto>(PoiErrorCodes.NotFound, PoiErrorMessages.NotFound);
        }

        if (poi.Status != PointOfInterestStatus.Active)
        {
            return Result.Failure<AdminPoiDetailDto>(PoiErrorCodes.Inactive, PoiErrorMessages.Inactive);
        }

        if (request.ExpectedUpdatedAtUtc != poi.UpdatedAtUtc)
        {
            return Result.Failure<AdminPoiDetailDto>(PoiErrorCodes.StaleVersion, PoiErrorMessages.StaleVersion);
        }

        var before = poi.VisitTips;
        var now = dateTimeProvider.UtcNow;
        if (poi.UpdateVisitTips(request.VisitTips, now))
        {
            string[] changedFields = [VisitTipsField];
            dbContext.AuditLogs.Add(AuditLog.CreatePoiUpdated(
                actorId.Value,
                poi.Id,
                JsonSerializer.Serialize(new { changes = new Dictionary<string, object?> { [VisitTipsField] = before } }, JsonOptions),
                JsonSerializer.Serialize(
                    new { changedFields, changes = new Dictionary<string, object?> { [VisitTipsField] = poi.VisitTips } },
                    JsonOptions),
                now));
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var detail = await AdminPoiDetailReader.ReadAsync(dbContext, poi.Id, cancellationToken)
            ?? throw new InvalidOperationException("The updated point of interest could not be read back.");
        return Result.Success(detail);
    }
}
