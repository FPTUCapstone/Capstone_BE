using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Media;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Create;

public sealed class CreatePoiCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    ITourMediaImageInspector? imageInspector = null,
    IPoiPhotoStorage? photoStorage = null,
    ILogger<CreatePoiCommandHandler>? logger = null)
    : IRequestHandler<CreatePoiCommand, Result<PoiResponseDto>>
{
    public const int MaxPhotos = 4;
    public const long MaxPhotoBytes = 5 * 1024 * 1024;

    private static readonly JsonSerializerOptions AuditJsonOptions =
        new(JsonSerializerDefaults.Web);

    public async Task<Result<PoiResponseDto>> Handle(
        CreatePoiCommand request,
        CancellationToken cancellationToken)
    {
        if (!currentUserService.UserId.HasValue)
        {
            return AdminAccessRequired();
        }

        var staff = await dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(
                user =>
                    user.Id == currentUserService.UserId.Value
                    && user.Role == UserRole.Staff
                    && user.Status == AccountStatus.Active,
                cancellationToken);

        if (staff is null)
        {
            return AdminAccessRequired();
        }

        var category = await dbContext.PoiCategories.FirstOrDefaultAsync(
            item => item.Id == request.CategoryId,
            cancellationToken);

        if (category is null)
        {
            return Result.Failure<PoiResponseDto>(
                PoiErrorCodes.ReferenceNotFound,
                "The selected POI category does not exist.");
        }

        var normalizedCommercialSourceUrl = string.IsNullOrWhiteSpace(request.CommercialSourceUrl)
            ? null
            : request.CommercialSourceUrl.Trim();
        var isCommercialCategory = PoiCategoryNames.IsCommercialCategory(category.Name);
        var hasCommercialMetadata = normalizedCommercialSourceUrl is not null
            || (request.EstimatedVisitCost.HasValue && (isCommercialCategory || request.EstimatedVisitCost.Value != 0m));

        if (hasCommercialMetadata)
        {
            if (!isCommercialCategory || request.EstimatedVisitCost is not (>= 0 and <= 9_999_999_999)
                || decimal.Truncate(request.EstimatedVisitCost.Value) != request.EstimatedVisitCost.Value
                || normalizedCommercialSourceUrl is not { Length: <= PointOfInterest.SourceUrlMaxLength } source
                || !Uri.TryCreate(source, UriKind.Absolute, out var sourceUri)
                || sourceUri.Scheme is not ("https" or "http"))
            {
                return Result.Failure<PoiResponseDto>(PoiErrorCodes.InvalidCommercialMetadata,
                    "For commercial locations, provide a whole VND reference price and a valid HTTP(S) source URL.");
            }
        }

        var requestedTagIds = request.TagIds?.Distinct().ToArray() ?? [];
        var tags = requestedTagIds.Length == 0
            ? []
            : await dbContext.Tags
                .Where(tag => requestedTagIds.Contains(tag.Id))
                .ToListAsync(cancellationToken);

        if (tags.Count != requestedTagIds.Length)
        {
            return Result.Failure<PoiResponseDto>(
                PoiErrorCodes.ReferenceNotFound,
                "One or more selected POI tags do not exist.");
        }

        var normalizedName = request.Name.Trim();
        var normalizedNameUpper = normalizedName.ToUpperInvariant();
        var normalizedLatitude = NormalizeCoordinate(request.Latitude!.Value);
        var normalizedLongitude = NormalizeCoordinate(request.Longitude!.Value);

        var existingPoiId = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(poi =>
                poi.Status == PointOfInterestStatus.Active
                && poi.Latitude == normalizedLatitude
                && poi.Longitude == normalizedLongitude
                && poi.Name.ToUpper() == normalizedNameUpper)
            .Select(poi => (long?)poi.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingPoiId.HasValue && !request.ConfirmDuplicate)
        {
            return Result.Failure<PoiResponseDto>(
                PoiErrorCodes.PossibleDuplicate,
                "An active POI with the same name and location already exists.",
                new Dictionary<string, object?>
                {
                    ["existingPoiId"] = existingPoiId.Value,
                });
        }

        var now = dateTimeProvider.UtcNow;
        var pointOfInterest = PointOfInterest.Create(
            category,
            normalizedName,
            normalizedLatitude,
            normalizedLongitude,
            staff.Id,
            now,
            request.Address,
            request.Description,
            request.IndoorOutdoor ?? IndoorOutdoorType.Outdoor,
            request.AverageVisitDurationMinutes
                ?? PointOfInterest.DefaultAverageVisitDurationMinutes,
            request.HasShelter ?? false,
            request.OpeningHoursStatus ?? OpeningHoursStatus.Verified);
        if (request.IndoorOutdoor.HasValue)
        {
            pointOfInterest.ReviewIndoorOutdoor(request.IndoorOutdoor.Value, now);
        }
        if (hasCommercialMetadata)
        {
            pointOfInterest.ConfigurePlanningMetadata(request.EstimatedVisitCost, normalizedCommercialSourceUrl!, now);
        }

        foreach (var hours in request.OpeningHours ?? [])
        {
            pointOfInterest.AddOpeningHour(PoiOpeningHour.Create(
                checked((byte)hours.DayOfWeek!.Value),
                hours.OpenTime,
                hours.CloseTime,
                hours.IsClosed));
        }

        foreach (var pause in request.OpeningBreaks ?? [])
        {
            var value = pause.ToValue();
            pointOfInterest.AddOpeningBreak(PoiOpeningBreak.Create(value.DayOfWeek, value.BreakStart, value.BreakEnd));
        }

        foreach (var tag in tags)
        {
            pointOfInterest.AddTag(tag);
        }

        if (request.Photos.Count > MaxPhotos
            || request.Photos.Any(photo => photo.Length is <= 0 or > MaxPhotoBytes))
            return InvalidPhoto();

        var attemptedUploads = new List<string>();
        var uploaded = new List<Uri>();
        var committed = false;
        try
        {
            if (request.Photos.Count > 0)
            {
                if (imageInspector is null || photoStorage is null) return StorageUnavailable();
                var inspected = new List<InspectedTourMediaImage>();
                foreach (var photo in request.Photos)
                {
                    var inspection = await imageInspector.InspectAsync(
                        new TourMediaImageSource(photo.Content, photo.Length, photo.FileName, photo.ContentType),
                        cancellationToken);
                    if (inspection.Image is null) return InvalidPhoto();
                    inspected.Add(inspection.Image);
                }

                foreach (var image in inspected)
                {
                    var publicId = $"poi-photos/{Guid.NewGuid():N}";
                    attemptedUploads.Add(publicId);
                    var uri = await photoStorage.UploadAsync(publicId, image, cancellationToken);
                    if (uri is null) return StorageUnavailable();
                    uploaded.Add(uri);
                }
            }

            var response = await dbContext.ExecuteInTransactionAsync(
                async transactionCancellationToken =>
                {
                    dbContext.PointsOfInterest.Add(pointOfInterest);
                    for (var index = 0; index < uploaded.Count; index++)
                    {
                        dbContext.PoiPhotos.Add(PoiPhoto.Create(
                            pointOfInterest, uploaded[index].AbsoluteUri, sortOrder: index));
                    }
                    await dbContext.SaveChangesAsync(transactionCancellationToken);

                    var persistedDto = ToResponse(pointOfInterest);
                    var audit = AuditLog.CreatePoiCreated(
                        staff.Id,
                        pointOfInterest.Id,
                        JsonSerializer.Serialize(persistedDto, AuditJsonOptions),
                        now);

                    dbContext.AuditLogs.Add(audit);
                    await dbContext.SaveChangesAsync(transactionCancellationToken);

                    return persistedDto;
                },
                cancellationToken);

            committed = true;
            return Result.Success(response);
        }
        finally
        {
            if (!committed)
                foreach (var publicId in attemptedUploads)
                    await DeleteUncommittedPhotoAsync(publicId);
        }
    }

    private static Result<PoiResponseDto> InvalidPhoto() =>
        Result.Failure<PoiResponseDto>(PoiErrorCodes.InvalidPhoto, "Upload up to four JPG, PNG or WebP images of 5 MB each.");

    private static Result<PoiResponseDto> StorageUnavailable() =>
        Result.Failure<PoiResponseDto>(PoiErrorCodes.PhotoStorageUnavailable, "POI image storage is unavailable.");

    private async Task DeleteUncommittedPhotoAsync(string publicId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await photoStorage!.DeleteAsync(publicId, timeout.Token);
        }
        catch (Exception exception)
        {
            logger?.LogWarning(exception, "Could not remove uncommitted POI photo {PublicId}", publicId);
        }
    }

    private static Result<PoiResponseDto> AdminAccessRequired() =>
        Result.Failure<PoiResponseDto>(
            PoiErrorCodes.AdminAccessRequired,
            PoiErrorMessages.AdminAccessRequired);

    private static decimal NormalizeCoordinate(decimal value) =>
        Math.Round(value, 6, MidpointRounding.AwayFromZero);

    private static PoiResponseDto ToResponse(PointOfInterest poi) =>
        new(
            poi.Id,
            poi.CategoryId,
            poi.Name,
            poi.Description,
            poi.Latitude,
            poi.Longitude,
            poi.Address,
            poi.IndoorOutdoor,
            poi.ScenicScore,
            poi.PhotoRating,
            poi.AverageVisitDurationMinutes,
            poi.HasShelter,
            poi.Status,
            poi.CreatedById
                ?? throw new InvalidOperationException("A persisted POI response must have a creator."),
            poi.CreatedAtUtc,
            poi.UpdatedAtUtc,
            poi.OpeningHours
                .OrderBy(hours => hours.DayOfWeek)
                .Select(hours => new PoiOpeningHourDto(
                    hours.DayOfWeek,
                    hours.OpenTime,
                    hours.CloseTime,
                    hours.IsClosed))
                .ToArray(),
            poi.PoiTags
                .Select(mapping => mapping.TagId)
                .OrderBy(tagId => tagId)
                .ToArray(),
            poi.EstimatedVisitCost,
            poi.SourceUrl,
            poi.OpeningHoursStatus,
            poi.OpeningBreaks
                .OrderBy(pause => pause.DayOfWeek)
                .Select(pause => new PoiOpeningBreakDto(pause.DayOfWeek, pause.BreakStart, pause.BreakEnd))
                .ToArray());
}