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

namespace TripMate.Application.Features.PointsOfInterest.Update;

public sealed class UpdatePoiCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IPoiDeactivationLock poiDeactivationLock)
    : IRequestHandler<UpdatePoiCommand, Result<UpdatePoiResultDto>>
{
    public async Task<Result<UpdatePoiResultDto>> Handle(
        UpdatePoiCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.UserId;
        if (!actorId.HasValue)
        {
            return AccessRequired();
        }

        return await dbContext.ExecuteInSerializableTransactionAsync(async token =>
        {
            await poiDeactivationLock.AcquireAsync(request.PoiId, token);

            // Serializable retains the account read lock until the mutation commits or rolls back.
            if (!await PoiManagementActor.IsActiveStaffOrAdministratorAsync(dbContext, actorId.Value, token))
            {
                return AccessRequired();
            }

            // Tracked on purpose: EF must see the child rows to delete the ones that are no longer wanted.
            var poi = await dbContext.PointsOfInterest
                .Include(p => p.OpeningHours)
                .Include(p => p.PoiTags)
                .FirstOrDefaultAsync(p => p.Id == request.PoiId, token);
            if (poi is null)
            {
                return Result.Failure<UpdatePoiResultDto>(PoiErrorCodes.NotFound, PoiErrorMessages.NotFound);
            }

            if (poi.Status != PointOfInterestStatus.Active)
            {
                return Result.Failure<UpdatePoiResultDto>(PoiErrorCodes.Inactive, PoiErrorMessages.Inactive);
            }

            if (request.ExpectedUpdatedAtUtc != poi.UpdatedAtUtc)
            {
                return Result.Failure<UpdatePoiResultDto>(
                    PoiErrorCodes.StaleVersion, PoiErrorMessages.StaleVersion);
            }

            var category = await dbContext.PoiCategories
                .FirstOrDefaultAsync(item => item.Id == request.CategoryId, token);
            if (category is null)
            {
                return Result.Failure<UpdatePoiResultDto>(
                    PoiErrorCodes.ReferenceNotFound, PoiUpdateErrorDetails.CategoryNotFoundMessage);
            }

            var requestedTagIds = (request.TagIds ?? []).Distinct().ToArray();
            var tags = requestedTagIds.Length == 0
                ? []
                : await dbContext.Tags
                    .Where(tag => requestedTagIds.Contains(tag.Id))
                    .ToListAsync(token);
            if (tags.Count != requestedTagIds.Length)
            {
                return Result.Failure<UpdatePoiResultDto>(
                    PoiErrorCodes.ReferenceNotFound, PoiUpdateErrorDetails.TagsNotFoundMessage);
            }

            if (poi.CategoryId != request.CategoryId)
            {
                var blocked = await CheckCategoryChangeAsync(poi.Id, token);
                if (blocked is not null)
                {
                    return blocked;
                }
            }

            var before = poi.ToMasterData();
            var after = PoiMasterData.Normalize(
                request.Name,
                request.CategoryId,
                request.Latitude!.Value,
                request.Longitude!.Value,
                request.Address,
                request.Description,
                request.IndoorOutdoor!.Value,
                request.AverageVisitDurationMinutes!.Value,
                request.HasShelter!.Value,
                (request.OpeningHours ?? []).Select(hour => new PoiOpeningHourValue(
                    checked((byte)hour.DayOfWeek!.Value),
                    hour.OpenTime,
                    hour.CloseTime,
                    hour.IsClosed)),
                requestedTagIds);

            var changedFields = before.ChangedFields(after);
            if (changedFields.Count == 0)
            {
                return await SuccessAsync(poi.Id, changedFields, token);
            }

            var duplicateFailure = await CheckDuplicateAsync(poi, before, after, request, token);
            if (duplicateFailure is not null)
            {
                return duplicateFailure;
            }

            var (referenceFailure, acknowledgement) =
                await CheckReferencesAsync(poi, before, after, request, token);
            if (referenceFailure is not null)
            {
                return referenceFailure;
            }

            var now = dateTimeProvider.UtcNow;
            poi.ApplyMasterData(after, category, tags, now);

            var (beforeData, afterData) = PoiUpdateAuditPayload.Build(
                before, after, changedFields, acknowledgement);
            dbContext.AuditLogs.Add(AuditLog.CreatePoiUpdated(
                actorId.Value, poi.Id, beforeData, afterData, now));

            // One save: the POI change and its audit row commit or fail together.
            await dbContext.SaveChangesAsync(token);

            return await SuccessAsync(poi.Id, changedFields, token);
        }, cancellationToken);
    }

    // Body added by the duplicate-check task. Null means no duplicate found (or it was confirmed).
    private Task<Result<UpdatePoiResultDto>?> CheckDuplicateAsync(
        PointOfInterest poi,
        PoiMasterData before,
        PoiMasterData after,
        UpdatePoiCommand request,
        CancellationToken cancellationToken) =>
        Task.FromResult<Result<UpdatePoiResultDto>?>(null);

    // Body added by the reference-confirmation task. A null failure means the update may proceed.
    private Task<(Result<UpdatePoiResultDto>? Failure, PoiReferenceAcknowledgement? Acknowledgement)>
        CheckReferencesAsync(
            PointOfInterest poi,
            PoiMasterData before,
            PoiMasterData after,
            UpdatePoiCommand request,
            CancellationToken cancellationToken) =>
        Task.FromResult<(Result<UpdatePoiResultDto>?, PoiReferenceAcknowledgement?)>((null, null));

    private async Task<Result<UpdatePoiResultDto>?> CheckCategoryChangeAsync(
        long poiId,
        CancellationToken cancellationToken)
    {
        var hasProviderLink = await dbContext.ProviderPoiLinks
            .AsNoTracking()
            .AnyAsync(link => link.PointOfInterestId == poiId, cancellationToken);
        var commercialServiceCount = await dbContext.CommercialServices
            .AsNoTracking()
            .CountAsync(service => service.PoiId == poiId, cancellationToken);
        if (!hasProviderLink && commercialServiceCount == 0)
        {
            return null;
        }

        return Result.Failure<UpdatePoiResultDto>(
            PoiErrorCodes.CategoryChangeBlocked,
            PoiErrorMessages.CategoryChangeBlocked,
            new Dictionary<string, object?>
            {
                [PoiUpdateErrorDetails.HasProviderLinkKey] = hasProviderLink,
                [PoiUpdateErrorDetails.CommercialServiceCountKey] = commercialServiceCount,
            });
    }

    private async Task<Result<UpdatePoiResultDto>> SuccessAsync(
        long poiId,
        IReadOnlyList<string> changedFields,
        CancellationToken cancellationToken)
    {
        var detail = await AdminPoiDetailReader.ReadAsync(dbContext, poiId, cancellationToken)
            ?? throw new InvalidOperationException("The updated point of interest could not be read back.");

        return Result.Success(new UpdatePoiResultDto(
            PoiUpdateMessages.Msg192,
            PoiUpdateMessages.Msg192Message,
            changedFields,
            detail));
    }

    private static Result<UpdatePoiResultDto> AccessRequired() =>
        Result.Failure<UpdatePoiResultDto>(
            ManagedPoiErrors.AccessRequired, PoiDeactivationErrors.Msg126Message);
}