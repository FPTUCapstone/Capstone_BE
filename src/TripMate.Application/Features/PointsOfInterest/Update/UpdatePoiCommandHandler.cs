using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Media;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.AdminDetail;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.PointsOfInterest.Deactivate;
using TripMate.Application.Features.PointsOfInterest.Detail;
using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Update;

public sealed class UpdatePoiCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IPoiDeactivationLock poiDeactivationLock,
    ITourMediaImageInspector? imageInspector = null,
    IPoiPhotoStorage? photoStorage = null,
    ILogger<UpdatePoiCommandHandler>? logger = null)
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

        var attemptedUploads = new List<string>();
        var committed = false;
        var transactionReadyToCommit = false;
        try
        {
            var result = await dbContext.ExecuteInSerializableTransactionAsync(async token =>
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
                    .Include(p => p.OpeningBreaks)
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

                    var existingPhotos = await dbContext.PoiPhotos
                    .Where(photo => photo.PointOfInterestId == poi.Id)
                    .OrderBy(photo => photo.SortOrder)
                    .ThenBy(photo => photo.Id)
                    .ToListAsync(token);
                    var existingPhotoIds = existingPhotos.Select(photo => photo.Id).ToHashSet();
                    var requestedRetainedIds = request.RetainedPhotoIds?.ToArray();
                    if (requestedRetainedIds is not null
                    && (requestedRetainedIds.Distinct().Count() != requestedRetainedIds.Length
                        || requestedRetainedIds.Any(id => !existingPhotoIds.Contains(id))))
                    {
                        return InvalidPhoto();
                    }

                    var retainedIds = requestedRetainedIds is null
                    ? existingPhotoIds
                    : requestedRetainedIds.ToHashSet();
                    var retainedPhotos = existingPhotos.Where(photo => retainedIds.Contains(photo.Id)).ToArray();
                    var removedPhotos = existingPhotos.Where(photo => !retainedIds.Contains(photo.Id)).ToArray();
                    var photosChanged = request.Photos.Count > 0
                    || (requestedRetainedIds is not null && removedPhotos.Length > 0);
                    var maxPhotos = Math.Max(CreatePoiCommandHandler.MaxPhotos, existingPhotos.Count);
                    if (photosChanged
                    && (retainedPhotos.Length + request.Photos.Count > maxPhotos
                        || request.Photos.Any(photo => photo.Length is <= 0 or > CreatePoiCommandHandler.MaxPhotoBytes)))
                    {
                        return InvalidPhoto();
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
                    requestedTagIds,
                    // A client that does not send the status keeps the stored one (UC-52 batch C, H3).
                    request.OpeningHoursStatus ?? poi.OpeningHoursStatus,
                    // A client that does not send breaks keeps those that still fit the new hours (batch D, B1).
                    request.OpeningBreaks is null
                        ? KeptBreaks(before, request.OpeningHours)
                        : request.OpeningBreaks.Select(pause => pause.ToValue()));

                    var changedFields = before.ChangedFields(after);
                    if (changedFields.Count == 0 && !photosChanged)
                    {
                        return await SuccessAsync(poi.Id, changedFields, token);
                    }

                    PoiReferenceAcknowledgement? acknowledgement = null;
                    if (changedFields.Count > 0)
                    {
                        var duplicateFailure = await CheckDuplicateAsync(poi, before, after, request, token);
                        if (duplicateFailure is not null)
                        {
                            return duplicateFailure;
                        }

                        var (referenceFailure, referenceAcknowledgement) =
                            await CheckReferencesAsync(poi, before, after, request, token);
                        if (referenceFailure is not null)
                        {
                            return referenceFailure;
                        }
                        acknowledgement = referenceAcknowledgement;
                    }

                    IReadOnlyList<Uri> uploadUrls = [];
                    if (photosChanged)
                    {
                        var uploadResult = await UploadPhotosAsync(request.Photos, attemptedUploads, token);
                        if (!uploadResult.IsSuccess)
                            return Result.Failure<UpdatePoiResultDto>(uploadResult.ErrorCode!, uploadResult.ErrorMessage!);
                        uploadUrls = uploadResult.Value;
                    }

                    var now = dateTimeProvider.UtcNow;
                    poi.ApplyMasterData(after, category, tags, now);
                    foreach (var photo in removedPhotos)
                        dbContext.PoiPhotos.Remove(photo);
                    var nextPhotoSortOrder = retainedPhotos.Select(photo => photo.SortOrder).DefaultIfEmpty(-1).Max() + 1;
                    foreach (var url in uploadUrls)
                        dbContext.PoiPhotos.Add(PoiPhoto.Create(poi, url.AbsoluteUri, sortOrder: nextPhotoSortOrder++));

                    var allChangedFields = changedFields.ToList();
                    if (photosChanged)
                        allChangedFields.Add(PoiMasterDataFields.Photos);
                    allChangedFields.Sort(StringComparer.Ordinal);

                    var (beforeData, afterData) = PoiUpdateAuditPayload.Build(
                    before,
                    after,
                    allChangedFields,
                    acknowledgement,
                    photosChanged ? existingPhotos.Select(photo => (object)photo.Url).ToArray() : null,
                    photosChanged
                        ? retainedPhotos.Select(photo => (object)photo.Url)
                            .Concat(uploadUrls.Select(url => (object)url.AbsoluteUri)).ToArray()
                        : null);
                    dbContext.AuditLogs.Add(AuditLog.CreatePoiUpdated(
                    actorId.Value, poi.Id, beforeData, afterData, now));
                    // POI version, photo rows and audit share one save and transaction.
                    await dbContext.SaveChangesAsync(token);
                    var success = await SuccessAsync(poi.Id, allChangedFields, token);
                    // Commit acknowledgement can be lost after SQL committed. Retain uploaded assets
                    // from this point onward so a successful SQL commit cannot reference deleted media.
                    transactionReadyToCommit = true;
                    return success;
                }, cancellationToken);

            if (result.IsSuccess)
            {
                committed = true;
            }
            return result;
        }
        finally
        {
            if (!committed && !transactionReadyToCommit)
                foreach (var publicId in attemptedUploads)
                    await DeletePhotoAsync(publicId);
            else if (!committed && attemptedUploads.Count > 0)
                logger?.LogWarning(
                    "POI {PoiId} update commit outcome is unknown; retaining uploaded photos for reconciliation.",
                    request.PoiId);
        }
    }

    private async Task<Result<IReadOnlyList<Uri>>> UploadPhotosAsync(
        IReadOnlyList<PoiPhotoFile> photos,
        List<string> attemptedUploads,
        CancellationToken cancellationToken)
    {
        if (photos.Count == 0)
            return Result.Success<IReadOnlyList<Uri>>([]);
        if (imageInspector is null || photoStorage is null)
            return PhotoStorageUnavailable();

        var inspectedImages = new List<InspectedTourMediaImage>(photos.Count);
        foreach (var photo in photos)
        {
            var inspected = await imageInspector.InspectAsync(
                new TourMediaImageSource(photo.Content, photo.Length, photo.FileName, photo.ContentType),
                cancellationToken);
            if (inspected.Image is null)
                return InvalidUploadedPhoto();
            inspectedImages.Add(inspected.Image);
        }

        var uploaded = new List<Uri>(inspectedImages.Count);
        foreach (var image in inspectedImages)
        {
            var publicId = $"poi-photos/{Guid.NewGuid():N}";
            attemptedUploads.Add(publicId);
            var url = await photoStorage.UploadAsync(publicId, image, cancellationToken);
            if (url is null)
                return PhotoStorageUnavailable();
            uploaded.Add(url);
        }
        return Result.Success<IReadOnlyList<Uri>>(uploaded);
    }

    private async Task DeletePhotoAsync(string publicId)
    {
        if (photoStorage is null)
            return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await photoStorage.DeleteAsync(publicId, timeout.Token);
        }
        catch (Exception exception)
        {
            logger?.LogWarning(exception, "Could not remove POI photo {PublicId}", publicId);
        }
    }

    /// <summary>The stored breaks that still lie inside the requested hours (a client that sends no breaks).</summary>
    private static IEnumerable<PoiOpeningBreakValue> KeptBreaks(
        PoiMasterData stored,
        IReadOnlyCollection<CreatePoiOpeningHourInput>? hours) =>
        (stored.OpeningBreaks ?? []).Where(pause =>
            hours?.FirstOrDefault(day => day?.DayOfWeek == pause.DayOfWeek)
                is { IsClosed: false, OpenTime: { } open, CloseTime: { } close }
            && pause.BreakStart > open
            && pause.BreakEnd < close);

    private static Result<UpdatePoiResultDto> InvalidPhoto() =>
        Result.Failure<UpdatePoiResultDto>(
            PoiErrorCodes.InvalidPhoto,
            "The selected POI photos are invalid. Review the image format, size and allowed count.");

    private static Result<IReadOnlyList<Uri>> InvalidUploadedPhoto() =>
        Result.Failure<IReadOnlyList<Uri>>(
            PoiErrorCodes.InvalidPhoto,
            "The selected POI photos are invalid. Review the image format, size and allowed count.");

    private static Result<IReadOnlyList<Uri>> PhotoStorageUnavailable() =>
        Result.Failure<IReadOnlyList<Uri>>(
            PoiErrorCodes.PhotoStorageUnavailable,
            "POI image storage is unavailable.");

    // Null means no duplicate found (or it was confirmed). Skipped when neither name nor coordinates
    // changed, so a legacy duplicate does not block unrelated edits.
    private async Task<Result<UpdatePoiResultDto>?> CheckDuplicateAsync(
        PointOfInterest poi,
        PoiMasterData before,
        PoiMasterData after,
        UpdatePoiCommand request,
        CancellationToken cancellationToken)
    {
        var changedFields = before.ChangedFields(after);
        if (!changedFields.Contains(PoiMasterDataFields.Name)
            && !changedFields.Contains(PoiMasterDataFields.Latitude)
            && !changedFields.Contains(PoiMasterDataFields.Longitude))
        {
            return null;
        }

        var poiId = poi.Id;
        var latitude = after.Latitude;
        var longitude = after.Longitude;
        var nameUpper = after.Name.ToUpperInvariant();
        var existingPoiId = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(other =>
                other.Id != poiId
                && other.Status == PointOfInterestStatus.Active
                && other.Latitude == latitude
                && other.Longitude == longitude
                && other.Name.ToUpper() == nameUpper)
            .Select(other => (long?)other.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (!existingPoiId.HasValue || request.ConfirmDuplicate)
        {
            return null;
        }

        return Result.Failure<UpdatePoiResultDto>(
            PoiErrorCodes.PossibleDuplicate,
            PoiUpdateErrorDetails.PossibleDuplicateMessage,
            new Dictionary<string, object?>
            {
                [PoiUpdateErrorDetails.ExistingPoiIdKey] = existingPoiId.Value,
            });
    }

    // A null failure means the update may proceed. The acknowledgement is set only when the MSG194
    // confirmation was required and given, so the audit row records it.
    private async Task<(Result<UpdatePoiResultDto>? Failure, PoiReferenceAcknowledgement? Acknowledgement)>
        CheckReferencesAsync(
            PointOfInterest poi,
            PoiMasterData before,
            PoiMasterData after,
            UpdatePoiCommand request,
            CancellationToken cancellationToken)
    {
        if (!before.IsPlanningAffecting(after))
        {
            return (null, null);
        }

        var activeRouteIds = await PoiReferenceSnapshot.ActiveRoutes(dbContext, poi.Id)
            .Select(route => route.Id)
            .OrderBy(id => id)
            .ToListAsync(cancellationToken);
        var snapshot = await PoiReferenceSnapshot.ReadAsync(
            dbContext, poi.Id, activeRouteIds, cancellationToken);
        var itinerariesCount = snapshot.ItineraryIds.Count;
        var routesCount = snapshot.RouteIds.Count;
        var bookingsCount = snapshot.BookingIds.Count;
        if (itinerariesCount + routesCount + bookingsCount == 0)
        {
            return (null, null);
        }

        var currentToken = snapshot.CreateToken(poi.Id);
        if (!string.Equals(currentToken, request.ReferenceSnapshotToken, StringComparison.OrdinalIgnoreCase))
        {
            var failure = Result.Failure<UpdatePoiResultDto>(
                PoiDeactivationErrors.ReferenceMismatch,
                PoiDeactivationErrors.ReferenceMismatchMessage,
                new Dictionary<string, object?>
                {
                    [PoiUpdateErrorDetails.MessageCodeKey] = PoiDeactivationErrors.Msg194,
                    [PoiUpdateErrorDetails.ActiveItinerariesCountKey] = itinerariesCount,
                    [PoiUpdateErrorDetails.ActiveRoutesCountKey] = routesCount,
                    [PoiUpdateErrorDetails.OpenCommercialBookingsCountKey] = bookingsCount,
                    [PoiUpdateErrorDetails.ReferenceSnapshotTokenKey] = currentToken,
                });
            return (failure, null);
        }

        return (null, new PoiReferenceAcknowledgement(itinerariesCount, routesCount, bookingsCount, currentToken));
    }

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