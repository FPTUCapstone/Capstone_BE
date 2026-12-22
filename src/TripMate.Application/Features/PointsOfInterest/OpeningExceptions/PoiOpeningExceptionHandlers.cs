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

namespace TripMate.Application.Features.PointsOfInterest.OpeningExceptions;

/// <summary>
/// Staff and Administrators keep the special days of a place (UC-52 batch D, B3). Each change writes a POI_UPDATE
/// audit row with the field <see cref="Field"/>. A past day can neither be added nor removed: it is history.
/// </summary>
public sealed class PoiOpeningExceptionHandlers(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<ListPoiOpeningExceptionsQuery, Result<PoiOpeningExceptionListDto>>,
      IRequestHandler<UpsertPoiOpeningExceptionCommand, Result<PoiOpeningExceptionListDto>>,
      IRequestHandler<DeletePoiOpeningExceptionCommand, Result<PoiOpeningExceptionListDto>>
{
    public const string Field = "openingExceptions";

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result<PoiOpeningExceptionListDto>> Handle(
        ListPoiOpeningExceptionsQuery request,
        CancellationToken cancellationToken)
    {
        var access = await CheckAccessAsync(cancellationToken);
        if (access is not null)
        {
            return access;
        }

        if (!await dbContext.PointsOfInterest.AnyAsync(poi => poi.Id == request.PoiId, cancellationToken))
        {
            return Fail(PoiErrorCodes.NotFound, PoiErrorMessages.NotFound);
        }

        return Result.Success(await UpcomingAsync(request.PoiId, cancellationToken));
    }

    public async Task<Result<PoiOpeningExceptionListDto>> Handle(
        UpsertPoiOpeningExceptionCommand request,
        CancellationToken cancellationToken)
    {
        var (poi, failure) = await LoadEditableAsync(request.PoiId, request.Date, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var actorId = currentUserService.UserId!.Value;
        var now = dateTimeProvider.UtcNow;
        var existing = await dbContext.PoiOpeningExceptions
            .SingleOrDefaultAsync(
                item => item.PointOfInterestId == poi!.Id && item.Date == request.Date,
                cancellationToken);
        var before = existing is null ? null : PoiOpeningExceptionDto.From(existing);
        if (existing is null)
        {
            existing = PoiOpeningException.Create(
                poi!, request.Date, request.IsClosed, request.OpenTime, request.CloseTime, request.Note, actorId, now);
            dbContext.PoiOpeningExceptions.Add(existing);
        }
        else
        {
            existing.Update(request.IsClosed, request.OpenTime, request.CloseTime, request.Note, actorId, now);
        }

        var after = PoiOpeningExceptionDto.From(existing);
        if (before != after)
        {
            Audit(poi!.Id, actorId, before, after, now);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return Result.Success(await UpcomingAsync(poi!.Id, cancellationToken));
    }

    public async Task<Result<PoiOpeningExceptionListDto>> Handle(
        DeletePoiOpeningExceptionCommand request,
        CancellationToken cancellationToken)
    {
        var (poi, failure) = await LoadEditableAsync(request.PoiId, request.Date, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var existing = await dbContext.PoiOpeningExceptions
            .SingleOrDefaultAsync(
                item => item.PointOfInterestId == poi!.Id && item.Date == request.Date,
                cancellationToken);
        if (existing is not null)
        {
            dbContext.PoiOpeningExceptions.Remove(existing);
            Audit(
                poi!.Id,
                currentUserService.UserId!.Value,
                PoiOpeningExceptionDto.From(existing),
                null,
                dateTimeProvider.UtcNow);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return Result.Success(await UpcomingAsync(poi!.Id, cancellationToken));
    }

    private async Task<(PointOfInterest? Poi, Result<PoiOpeningExceptionListDto>? Failure)>
        LoadEditableAsync(long poiId, DateOnly date, CancellationToken cancellationToken)
    {
        if (await CheckAccessAsync(cancellationToken) is { } denied)
        {
            return (null, denied);
        }

        if (date < Today())
        {
            return (null, Fail(PoiErrorCodes.InvalidOpeningException, PoiErrorMessages.PastOpeningException));
        }

        var poi = await dbContext.PointsOfInterest.FirstOrDefaultAsync(item => item.Id == poiId, cancellationToken);
        if (poi is null)
        {
            return (null, Fail(PoiErrorCodes.NotFound, PoiErrorMessages.NotFound));
        }

        return poi.Status == PointOfInterestStatus.Active
            ? (poi, null)
            : (null, Fail(PoiErrorCodes.Inactive, PoiErrorMessages.Inactive));
    }

    private async Task<Result<PoiOpeningExceptionListDto>?> CheckAccessAsync(
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.UserId;
        return actorId.HasValue
            && await PoiManagementActor.IsActiveStaffOrAdministratorAsync(dbContext, actorId.Value, cancellationToken)
            ? null
            : Fail(ManagedPoiErrors.AccessRequired, PoiDeactivationErrors.Msg126Message);
    }

    private async Task<PoiOpeningExceptionListDto> UpcomingAsync(
        long poiId,
        CancellationToken cancellationToken)
    {
        var today = Today();
        var rows = await dbContext.PoiOpeningExceptions
            .AsNoTracking()
            .Where(item => item.PointOfInterestId == poiId && item.Date >= today)
            .OrderBy(item => item.Date)
            .ToListAsync(cancellationToken);
        return new PoiOpeningExceptionListDto(rows.Select(PoiOpeningExceptionDto.From).ToArray());
    }

    private void Audit(
        long poiId,
        long actorId,
        PoiOpeningExceptionDto? before,
        PoiOpeningExceptionDto? after,
        DateTimeOffset now)
    {
        string[] changedFields = [Field];
        dbContext.AuditLogs.Add(AuditLog.CreatePoiUpdated(
            actorId,
            poiId,
            JsonSerializer.Serialize(
                new { changes = new Dictionary<string, object?> { [Field] = before } },
                JsonOptions),
            JsonSerializer.Serialize(
                new { changedFields, changes = new Dictionary<string, object?> { [Field] = after } },
                JsonOptions),
            now));
    }

    private DateOnly Today() =>
        DateOnly.FromDateTime(dateTimeProvider.UtcNow.ToOffset(VietnamOffset).DateTime);

    private static Result<PoiOpeningExceptionListDto> Fail(string code, string message) =>
        Result.Failure<PoiOpeningExceptionListDto>(code, message);
}