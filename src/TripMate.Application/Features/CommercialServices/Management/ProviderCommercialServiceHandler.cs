using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Media;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.CommercialServices.Explore;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.CommercialServices.Management;

public sealed class ProviderCommercialServiceHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    ITourMediaImageInspector? imageInspector = null,
    IPoiPhotoStorage? photoStorage = null,
    ILogger<ProviderCommercialServiceHandler>? logger = null)
    : IRequestHandler<GetProviderWorkspaceProfileQuery, Result<ProviderWorkspaceProfileDto>>,
      IRequestHandler<ListProviderManagedServicesQuery, Result<IReadOnlyList<ProviderManagedServiceDto>>>,
      IRequestHandler<CreateProviderCommercialServiceCommand, Result<ProviderManagedServiceDto>>,
      IRequestHandler<UpdateProviderCommercialServiceCommand, Result<ProviderManagedServiceDto>>,
      IRequestHandler<UploadProviderCommercialServiceCoverCommand, Result<ProviderManagedServiceDto>>
{
    public const long MaxPhotoBytes = 5 * 1024 * 1024;
    public const decimal MaxPriceAmount = 999_999_999m;
    public const int MaxCapacity = 10_000;

    public async Task<Result<ProviderWorkspaceProfileDto>> Handle(
        GetProviderWorkspaceProfileQuery request,
        CancellationToken cancellationToken)
    {
        var provider = await ResolveActiveProviderAsync(asTracking: false, cancellationToken);
        if (provider is null)
        {
            return Forbidden<ProviderWorkspaceProfileDto>();
        }

        var linkedPois = await db.ProviderPoiLinks.AsNoTracking()
            .Where(link => link.ServiceProviderId == provider.Id && link.Poi.Status == PointOfInterestStatus.Active)
            .OrderBy(link => link.Poi.Name)
            .ThenBy(link => link.PointOfInterestId)
            .Select(link => new ProviderLinkedPoiDto(
                link.PointOfInterestId,
                link.Poi.Name,
                link.Poi.Address,
                link.Poi.Category != null ? link.Poi.Category.Name : provider.ServiceCategory,
                db.PoiPhotos
                    .Where(ph => ph.PointOfInterestId == link.PointOfInterestId)
                    .OrderBy(ph => ph.SortOrder)
                    .ThenBy(ph => ph.Id)
                    .Select(ph => ph.Url)
                    .FirstOrDefault()))
            .ToListAsync(cancellationToken);

        return Result.Success(new ProviderWorkspaceProfileDto(
            provider.Id,
            provider.Name,
            provider.ServiceCategory,
            provider.ContactEmail,
            provider.ContactPhone,
            linkedPois));
    }

    public async Task<Result<IReadOnlyList<ProviderManagedServiceDto>>> Handle(
        ListProviderManagedServicesQuery request,
        CancellationToken cancellationToken)
    {
        var provider = await ResolveActiveProviderAsync(asTracking: false, cancellationToken);
        if (provider is null)
        {
            return Forbidden<IReadOnlyList<ProviderManagedServiceDto>>();
        }

        var ownedPoiIds = await GetActiveLinkedPoiIdsAsync(provider.Id, cancellationToken);
        var paymentChannelReady = await HasReadyPaymentChannelAsync(provider.UserId, cancellationToken);
        var now = clock.UtcNow;

        var rows = await db.CommercialServices.AsNoTracking()
            .Where(service =>
                service.ServiceCategory == provider.ServiceCategory
                && (service.ProviderId == provider.Id
                    || (service.PoiId.HasValue && ownedPoiIds.Contains(service.PoiId.Value))))
            .OrderByDescending(service => service.LastUpdatedAtUtc)
            .ThenByDescending(service => service.Id)
            .Select(service => new
            {
                service.Id,
                service.PoiId,
                PoiName = service.PoiId.HasValue
                    ? db.PointsOfInterest.Where(p => p.Id == service.PoiId.Value).Select(p => p.Name).FirstOrDefault()
                    : null,
                service.Name,
                service.ServiceCategory,
                service.Description,
                service.PriceAmount,
                service.CurrencyCode,
                service.PriceUnit,
                service.PriceIncludesTax,
                service.RefundableDepositAmount,
                service.Capacity,
                service.AvailabilityStatus,
                service.CoverImageUrl,
                service.FulfilmentLocationLabel,
                service.PickupOrArrivalInstructions,
                service.CancellationPolicySummary,
                service.AttributesJson,
                FutureOpenSlotCount = db.ServiceAvailability.Count(slot =>
                    slot.ServiceId == service.Id && slot.StartsAtUtc > now && slot.Quantity > 0),
                service.LastUpdatedAtUtc,
                service.PaymentPolicy,
                service.DepositPercent,
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(item => new ProviderManagedServiceDto(
            item.Id,
            item.PoiId,
            item.PoiName,
            item.Name,
            item.ServiceCategory,
            item.Description,
            item.PriceAmount,
            item.CurrencyCode,
            item.PriceUnit,
            item.PriceIncludesTax,
            item.RefundableDepositAmount,
            item.Capacity,
            item.AvailabilityStatus,
            item.CoverImageUrl,
            item.FulfilmentLocationLabel,
            item.PickupOrArrivalInstructions,
            item.CancellationPolicySummary,
            CommercialServiceAttributeSanitizer.Sanitize(item.ServiceCategory, item.AttributesJson),
            item.FutureOpenSlotCount,
            item.LastUpdatedAtUtc,
            item.PaymentPolicy,
            item.DepositPercent,
            paymentChannelReady)).ToList();

        return Result.Success<IReadOnlyList<ProviderManagedServiceDto>>(items);
    }

    public async Task<Result<ProviderManagedServiceDto>> Handle(
        CreateProviderCommercialServiceCommand request,
        CancellationToken cancellationToken)
    {
        var provider = await ResolveActiveProviderAsync(asTracking: true, cancellationToken);
        if (provider is null)
        {
            return Forbidden<ProviderManagedServiceDto>();
        }

        var validated = ValidateInput(request.Input, provider.ServiceCategory);
        if (validated.IsFailure)
        {
            return Result.Failure<ProviderManagedServiceDto>(
                validated.ErrorCode ?? ProviderServiceErrors.InvalidInput,
                validated.ErrorMessage ?? "Dữ liệu dịch vụ không hợp lệ.");
        }

        var linkedPoi = await db.ProviderPoiLinks.AsNoTracking()
            .Where(link => link.ServiceProviderId == provider.Id
                && link.PointOfInterestId == request.Input.PoiId
                && link.Poi.Status == PointOfInterestStatus.Active)
            .Select(link => new { link.PointOfInterestId, link.Poi.Name })
            .SingleOrDefaultAsync(cancellationToken);

        if (linkedPoi is null)
        {
            return Invalid<ProviderManagedServiceDto>("Vui lòng chọn địa điểm thương mại hợp lệ đã liên kết với tài khoản.");
        }

        var now = clock.UtcNow;
        var entity = CommercialService.Create(
            provider,
            provider.ServiceCategory,
            validated.Value.Name,
            validated.Value.PriceAmount,
            validated.Value.PriceUnit,
            validated.Value.AvailabilityStatus,
            "VND",
            validated.Value.PriceIncludesTax,
            validated.Value.RefundableDepositAmount,
            validated.Value.CoverImageUrl,
            validated.Value.AttributesJson,
            now,
            validated.Value.Description,
            linkedPoi.PointOfInterestId,
            validated.Value.Capacity,
            validated.Value.FulfilmentLocationLabel,
            validated.Value.PickupOrArrivalInstructions,
            validated.Value.CancellationPolicySummary);

        db.CommercialServices.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        var paymentChannelReady = await HasReadyPaymentChannelAsync(provider.UserId, cancellationToken);
        return Result.Success(ToDto(entity, linkedPoi.Name, futureOpenSlotCount: 0, paymentChannelReady));
    }

    public async Task<Result<ProviderManagedServiceDto>> Handle(
        UpdateProviderCommercialServiceCommand request,
        CancellationToken cancellationToken)
    {
        if (request.ServiceId <= 0)
        {
            return NotFound<ProviderManagedServiceDto>();
        }

        var provider = await ResolveActiveProviderAsync(asTracking: true, cancellationToken);
        if (provider is null)
        {
            return Forbidden<ProviderManagedServiceDto>();
        }

        var validated = ValidateInput(request.Input, provider.ServiceCategory);
        if (validated.IsFailure)
        {
            return Result.Failure<ProviderManagedServiceDto>(
                validated.ErrorCode ?? ProviderServiceErrors.InvalidInput,
                validated.ErrorMessage ?? "Dữ liệu dịch vụ không hợp lệ.");
        }

        var ownedPoiIds = await GetActiveLinkedPoiIdsAsync(provider.Id, cancellationToken);
        if (!ownedPoiIds.Contains(request.Input.PoiId))
        {
            return Invalid<ProviderManagedServiceDto>("Vui lòng chọn địa điểm thương mại hợp lệ đã liên kết với tài khoản.");
        }

        var entity = await db.CommercialServices.AsTracking()
            .FirstOrDefaultAsync(service =>
                service.Id == request.ServiceId
                && service.ServiceCategory == provider.ServiceCategory
                && (service.ProviderId == provider.Id
                    || (service.PoiId.HasValue && ownedPoiIds.Contains(service.PoiId.Value))),
                cancellationToken);

        if (entity is null)
        {
            return NotFound<ProviderManagedServiceDto>();
        }

        var now = clock.UtcNow;
        if (validated.Value.Capacity is int newCapacity)
        {
            var maxFutureSlotQuantity = await db.ServiceAvailability.AsNoTracking()
                .Where(slot => slot.ServiceId == entity.Id && slot.StartsAtUtc > now && slot.Quantity > 0)
                .Select(slot => (int?)slot.Quantity)
                .MaxAsync(cancellationToken);
            if (maxFutureSlotQuantity.HasValue && newCapacity < maxFutureSlotQuantity.Value)
            {
                return Invalid<ProviderManagedServiceDto>(
                    $"Sức chứa mới ({newCapacity}) thấp hơn số lượng đã công bố trong lịch tương lai ({maxFutureSlotQuantity.Value}). Vui lòng giảm số lượng trong Lịch dịch vụ trước.");
            }
        }

        if (entity.ProviderId != provider.Id)
        {
            entity.ReassignProvider(provider);
        }

        entity.Update(
            validated.Value.Name,
            validated.Value.PriceAmount,
            validated.Value.PriceUnit,
            validated.Value.AvailabilityStatus,
            validated.Value.PriceIncludesTax,
            validated.Value.RefundableDepositAmount,
            validated.Value.CoverImageUrl,
            validated.Value.AttributesJson,
            now,
            validated.Value.Description,
            request.Input.PoiId,
            validated.Value.Capacity,
            validated.Value.FulfilmentLocationLabel,
            validated.Value.PickupOrArrivalInstructions,
            validated.Value.CancellationPolicySummary);

        await db.SaveChangesAsync(cancellationToken);

        var poiName = await db.PointsOfInterest.AsNoTracking()
            .Where(p => p.Id == request.Input.PoiId)
            .Select(p => p.Name)
            .FirstOrDefaultAsync(cancellationToken);
        var openSlotCount = await db.ServiceAvailability.AsNoTracking()
            .CountAsync(slot => slot.ServiceId == entity.Id && slot.StartsAtUtc > now && slot.Quantity > 0, cancellationToken);

        var paymentChannelReady = await HasReadyPaymentChannelAsync(provider.UserId, cancellationToken);
        return Result.Success(ToDto(entity, poiName, openSlotCount, paymentChannelReady));
    }

    public async Task<Result<ProviderManagedServiceDto>> Handle(
        UploadProviderCommercialServiceCoverCommand request,
        CancellationToken cancellationToken)
    {
        if (request.ServiceId <= 0)
        {
            return NotFound<ProviderManagedServiceDto>();
        }

        var provider = await ResolveActiveProviderAsync(asTracking: true, cancellationToken);
        if (provider is null)
        {
            return Forbidden<ProviderManagedServiceDto>();
        }

        if (provider.ServiceCategory == CommercialService.CategoryHotel)
        {
            return Result.Failure<ProviderManagedServiceDto>(
                ProviderServiceErrors.CategoryNotSupported,
                "Tài khoản lưu trú quản lý ảnh tại mục Lưu trú.");
        }

        if (request.Photo.Length is <= 0 or > MaxPhotoBytes)
        {
            return InvalidPhoto<ProviderManagedServiceDto>();
        }

        var ownedPoiIds = await GetActiveLinkedPoiIdsAsync(provider.Id, cancellationToken);
        var entity = await db.CommercialServices.AsTracking()
            .FirstOrDefaultAsync(service =>
                service.Id == request.ServiceId
                && service.ServiceCategory == provider.ServiceCategory
                && (service.ProviderId == provider.Id
                    || (service.PoiId.HasValue && ownedPoiIds.Contains(service.PoiId.Value))),
                cancellationToken);

        if (entity is null)
        {
            return NotFound<ProviderManagedServiceDto>();
        }

        if (imageInspector is null || photoStorage is null)
        {
            return StorageUnavailable<ProviderManagedServiceDto>();
        }

        var inspection = await imageInspector.InspectAsync(
            new TourMediaImageSource(request.Photo.Content, request.Photo.Length, request.Photo.FileName, request.Photo.ContentType),
            cancellationToken);
        if (inspection.Image is null)
        {
            return InvalidPhoto<ProviderManagedServiceDto>();
        }

        var publicId = $"commercial-services/{entity.Id}/{Guid.NewGuid():N}";
        var uploadedUri = await photoStorage.UploadAsync(publicId, inspection.Image, cancellationToken);
        if (uploadedUri is null)
        {
            return StorageUnavailable<ProviderManagedServiceDto>();
        }

        var committed = false;
        try
        {
            var now = clock.UtcNow;
            if (entity.ProviderId != provider.Id)
            {
                entity.ReassignProvider(provider);
            }

            entity.SetCoverImageUrl(uploadedUri.AbsoluteUri, now);
            await db.SaveChangesAsync(cancellationToken);
            committed = true;

            var poiName = entity.PoiId.HasValue
                ? await db.PointsOfInterest.AsNoTracking()
                    .Where(p => p.Id == entity.PoiId.Value)
                    .Select(p => p.Name)
                    .FirstOrDefaultAsync(cancellationToken)
                : null;
            var openSlotCount = await db.ServiceAvailability.AsNoTracking()
                .CountAsync(slot => slot.ServiceId == entity.Id && slot.StartsAtUtc > now && slot.Quantity > 0, cancellationToken);

            var paymentChannelReady = await HasReadyPaymentChannelAsync(provider.UserId, cancellationToken);
            return Result.Success(ToDto(entity, poiName, openSlotCount, paymentChannelReady));
        }
        finally
        {
            if (!committed)
            {
                await DeleteUncommittedPhotoAsync(publicId);
            }
        }
    }

    private async Task<ServiceProvider?> ResolveActiveProviderAsync(bool asTracking, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long actorId || actorId <= 0 || currentUser.Role != nameof(UserRole.ServiceProvider))
        {
            return null;
        }

        var query = asTracking ? db.ServiceProviders.AsTracking() : db.ServiceProviders.AsNoTracking();
        return await query.SingleOrDefaultAsync(
            provider => provider.UserId == actorId
                && provider.Status == ServiceProvider.StatusActive
                && provider.User != null
                && provider.User.Role == UserRole.ServiceProvider
                && provider.User.Status == AccountStatus.Active
                && !provider.User.MustChangePassword,
            cancellationToken);
    }

    private Task<List<long>> GetActiveLinkedPoiIdsAsync(long providerId, CancellationToken cancellationToken) =>
        db.ProviderPoiLinks.AsNoTracking()
            .Where(link => link.ServiceProviderId == providerId && link.Poi.Status == PointOfInterestStatus.Active)
            .Select(link => link.PointOfInterestId)
            .ToListAsync(cancellationToken);

    private Task<bool> HasReadyPaymentChannelAsync(long? providerUserId, CancellationToken cancellationToken) =>
        providerUserId is long userId
            ? db.OperatorPaymentChannels.AsNoTracking()
                .AnyAsync(channel => channel.TourOperatorUserId == userId
                    && channel.Status == OperatorPaymentChannel.StatusReady, cancellationToken)
            : Task.FromResult(false);

    private static Result<ValidatedServiceFields> ValidateInput(
        SaveProviderCommercialServiceInput? input,
        string category)
    {
        if (input is null)
        {
            return Invalid<ValidatedServiceFields>("Dữ liệu dịch vụ không hợp lệ.");
        }

        if (input.PoiId <= 0)
        {
            return Invalid<ValidatedServiceFields>("Vui lòng chọn địa điểm liên kết cho dịch vụ.");
        }

        var name = input.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) || name.Length > CommercialService.NameMaxLength)
        {
            return Invalid<ValidatedServiceFields>($"Tên dịch vụ là bắt buộc và tối đa {CommercialService.NameMaxLength} ký tự.");
        }

        var description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        if (description is { Length: > CommercialService.DescriptionMaxLength })
        {
            return Invalid<ValidatedServiceFields>($"Mô tả dịch vụ tối đa {CommercialService.DescriptionMaxLength} ký tự.");
        }

        if (input.PriceAmount < 0 || input.PriceAmount > MaxPriceAmount
            || decimal.Round(input.PriceAmount, 2) != input.PriceAmount)
        {
            return Invalid<ValidatedServiceFields>("Giá dịch vụ phải từ 0 đến 999.999.999 VND (tối đa 2 chữ số thập phân).");
        }

        var priceUnit = input.PriceUnit?.Trim() ?? string.Empty;
        if (!IsAllowedPriceUnitForCategory(category, priceUnit))
        {
            return Invalid<ValidatedServiceFields>("Đơn vị tính giá không phù hợp với loại hình dịch vụ.");
        }

        // TM-231 P8: a hotel room has no availability slots; its room count caps how many rooms one request can ask for.
        if (category == CommercialService.CategoryHotel && input.Capacity is null)
        {
            return Invalid<ValidatedServiceFields>("Số phòng của loại phòng là bắt buộc.");
        }

        if (input.Capacity is <= 0 or > MaxCapacity)
        {
            return Invalid<ValidatedServiceFields>($"Sức chứa tối đa phải từ 1 đến {MaxCapacity}.");
        }

        if (input.RefundableDepositAmount is < 0 or > MaxPriceAmount
            || (input.RefundableDepositAmount.HasValue
                && decimal.Round(input.RefundableDepositAmount.Value, 2) != input.RefundableDepositAmount.Value))
        {
            return Invalid<ValidatedServiceFields>("Tiền đặt cọc không hợp lệ.");
        }

        var availabilityStatus = string.IsNullOrWhiteSpace(input.AvailabilityStatus)
            ? CommercialService.AvailabilityAvailable
            : input.AvailabilityStatus.Trim();
        if (availabilityStatus is not (CommercialService.AvailabilityAvailable or CommercialService.AvailabilityUnavailable))
        {
            return Invalid<ValidatedServiceFields>("Trạng thái dịch vụ chỉ nhận Available hoặc Unavailable.");
        }

        var coverImageUrl = string.IsNullOrWhiteSpace(input.CoverImageUrl) ? null : input.CoverImageUrl.Trim();
        if (coverImageUrl is not null)
        {
            if (coverImageUrl.Length > CommercialService.CoverImageUrlMaxLength
                || !Uri.TryCreate(coverImageUrl, UriKind.Absolute, out var coverUri)
                || coverUri.Scheme != Uri.UriSchemeHttps)
            {
                return Invalid<ValidatedServiceFields>("Ảnh bìa phải là đường dẫn HTTPS hợp lệ (tối đa 500 ký tự).");
            }
        }

        var fulfilmentLocation = string.IsNullOrWhiteSpace(input.FulfilmentLocationLabel)
            ? null
            : input.FulfilmentLocationLabel.Trim();
        if (fulfilmentLocation is { Length: > CommercialService.FulfilmentLocationLabelMaxLength })
        {
            return Invalid<ValidatedServiceFields>($"Địa điểm phục vụ tối đa {CommercialService.FulfilmentLocationLabelMaxLength} ký tự.");
        }

        var instructions = string.IsNullOrWhiteSpace(input.PickupOrArrivalInstructions)
            ? null
            : input.PickupOrArrivalInstructions.Trim();
        if (instructions is { Length: > CommercialService.PickupOrArrivalInstructionsMaxLength })
        {
            return Invalid<ValidatedServiceFields>($"Hướng dẫn nhận dịch vụ tối đa {CommercialService.PickupOrArrivalInstructionsMaxLength} ký tự.");
        }

        var cancellationPolicy = string.IsNullOrWhiteSpace(input.CancellationPolicySummary)
            ? null
            : input.CancellationPolicySummary.Trim();
        if (cancellationPolicy is { Length: > CommercialService.CancellationPolicySummaryMaxLength })
        {
            return Invalid<ValidatedServiceFields>($"Lưu ý cho khách tối đa {CommercialService.CancellationPolicySummaryMaxLength} ký tự.");
        }

        string? attributesJson = null;
        if (input.Attributes is { Count: > 0 })
        {
            var rawJson = JsonSerializer.Serialize(input.Attributes);
            if (!LateFeePolicy.ValidTerms(category, rawJson, input.RefundableDepositAmount))
                return Invalid<ValidatedServiceFields>("Kiểm tra mức bảo đảm, phí trả trễ, số phút miễn phí và mức trần.");
            var sanitized = CommercialServiceAttributeSanitizer.Sanitize(category, rawJson);
            if (sanitized.Count > 0)
            {
                attributesJson = JsonSerializer.Serialize(sanitized);
                if (attributesJson.Length > CommercialService.AttributesJsonMaxLength)
                {
                    return Invalid<ValidatedServiceFields>("Thông tin thuộc tính dịch vụ vượt quá giới hạn cho phép.");
                }
            }
        }

        return Result.Success(new ValidatedServiceFields(
            name,
            description,
            input.PriceAmount,
            priceUnit,
            input.Capacity,
            availabilityStatus,
            input.PriceIncludesTax,
            input.RefundableDepositAmount,
            coverImageUrl,
            fulfilmentLocation,
            instructions,
            cancellationPolicy,
            attributesJson));
    }

    private static bool IsAllowedPriceUnitForCategory(string category, string priceUnit) => category switch
    {
        CommercialService.CategoryVehicle => priceUnit is CommercialService.PriceUnitPerDay or CommercialService.PriceUnitPerItem,
        CommercialService.CategoryRestaurant => priceUnit is CommercialService.PriceUnitPerPerson or CommercialService.PriceUnitPerItem,
        CommercialService.CategoryHotel => priceUnit == CommercialService.PriceUnitPerNight,
        _ => CommercialService.AllowedPriceUnits.Contains(priceUnit),
    };

    private static ProviderManagedServiceDto ToDto(
        CommercialService service,
        string? poiName,
        int futureOpenSlotCount,
        bool paymentChannelReady) =>
        new(
            service.Id,
            service.PoiId,
            poiName,
            service.Name,
            service.ServiceCategory,
            service.Description,
            service.PriceAmount,
            service.CurrencyCode,
            service.PriceUnit,
            service.PriceIncludesTax,
            service.RefundableDepositAmount,
            service.Capacity,
            service.AvailabilityStatus,
            service.CoverImageUrl,
            service.FulfilmentLocationLabel,
            service.PickupOrArrivalInstructions,
            service.CancellationPolicySummary,
            CommercialServiceAttributeSanitizer.Sanitize(service.ServiceCategory, service.AttributesJson),
            futureOpenSlotCount,
            service.LastUpdatedAtUtc,
            service.PaymentPolicy,
            service.DepositPercent,
            paymentChannelReady);

    private async Task DeleteUncommittedPhotoAsync(string publicId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await photoStorage!.DeleteAsync(publicId, timeout.Token);
        }
        catch (Exception exception)
        {
            logger?.LogWarning(exception, "Could not remove uncommitted service cover image {PublicId}", publicId);
        }
    }

    private static Result<T> Forbidden<T>() =>
        Result.Failure<T>(ProviderServiceErrors.Forbidden, "Tài khoản đối tác dịch vụ đang hoạt động là bắt buộc.");

    private static Result<T> NotFound<T>() =>
        Result.Failure<T>(ProviderServiceErrors.NotFound, "Không tìm thấy dịch vụ cần thao tác.");

    private static Result<T> Invalid<T>(string message) =>
        Result.Failure<T>(ProviderServiceErrors.InvalidInput, message);

    private static Result<T> InvalidPhoto<T>() =>
        Result.Failure<T>(ProviderServiceErrors.InvalidPhoto, "Vui lòng tải ảnh JPG, PNG hoặc WebP dung lượng tối đa 5 MB.");

    private static Result<T> StorageUnavailable<T>() =>
        Result.Failure<T>(ProviderServiceErrors.PhotoStorageUnavailable, "Dịch vụ lưu trữ ảnh hiện đang tạm gián đoạn. Vui lòng thử lại.");

    private sealed record ValidatedServiceFields(
        string Name,
        string? Description,
        decimal PriceAmount,
        string PriceUnit,
        int? Capacity,
        string AvailabilityStatus,
        bool PriceIncludesTax,
        decimal? RefundableDepositAmount,
        string? CoverImageUrl,
        string? FulfilmentLocationLabel,
        string? PickupOrArrivalInstructions,
        string? CancellationPolicySummary,
        string? AttributesJson);
}