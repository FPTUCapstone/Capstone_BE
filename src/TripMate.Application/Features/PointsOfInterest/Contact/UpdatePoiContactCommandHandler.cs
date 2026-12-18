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

namespace TripMate.Application.Features.PointsOfInterest.Contact;

public sealed class UpdatePoiContactCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IPoiDeactivationLock poiLock)
    : IRequestHandler<UpdatePoiContactCommand, Result<AdminPoiDetailDto>>
{
    public const string PhoneNumberField = "phoneNumber";
    public const string WebsiteUrlField = "websiteUrl";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<Result<AdminPoiDetailDto>> Handle(
        UpdatePoiContactCommand request, CancellationToken cancellationToken) =>
        dbContext.ExecuteInSerializableResultTransactionAsync(
            token => SaveAsync(request, token), cancellationToken);

    private async Task<Result<AdminPoiDetailDto>> SaveAsync(
        UpdatePoiContactCommand request,
        CancellationToken cancellationToken)
    {
        await poiLock.AcquireAsync(request.PoiId, cancellationToken);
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

        var before = new Dictionary<string, object?>
        {
            [PhoneNumberField] = poi.PhoneNumber,
            [WebsiteUrlField] = poi.WebsiteUrl,
            ["googleMapsUrl"] = poi.GoogleMapsUrl,
            ["googlePlaceId"] = poi.GooglePlaceId,
        };
        var now = dateTimeProvider.UtcNow;
        var changed = poi.UpdateContact(request.PhoneNumber, request.WebsiteUrl, now);
        if (request.GoogleMaps is { } maps)
            changed |= poi.UpdateGoogleMaps(maps.Url, maps.PlaceId, now);
        if (changed)
        {
            var after = new Dictionary<string, object?>
            {
                [PhoneNumberField] = poi.PhoneNumber,
                [WebsiteUrlField] = poi.WebsiteUrl,
                ["googleMapsUrl"] = poi.GoogleMapsUrl,
                ["googlePlaceId"] = poi.GooglePlaceId,
            };
            var changedFields = after.Keys.Where(key => !Equals(before[key], after[key])).Order(StringComparer.Ordinal).ToArray();
            dbContext.AuditLogs.Add(AuditLog.CreatePoiUpdated(
                actorId.Value,
                poi.Id,
                JsonSerializer.Serialize(new { changes = Pick(before, changedFields) }, JsonOptions),
                JsonSerializer.Serialize(new { changedFields, changes = Pick(after, changedFields) }, JsonOptions),
                now));
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var detail = await AdminPoiDetailReader.ReadAsync(dbContext, poi.Id, cancellationToken)
            ?? throw new InvalidOperationException("The updated point of interest could not be read back.");
        return Result.Success(detail);
    }

    private static Dictionary<string, object?> Pick(Dictionary<string, object?> values, IEnumerable<string> fields) =>
        fields.ToDictionary(field => field, field => values[field], StringComparer.Ordinal);
}