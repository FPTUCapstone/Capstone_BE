using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.Management;

public static class ProviderServiceErrors
{
    public const string Forbidden = "ProviderService.Forbidden";
    public const string NotFound = "ProviderService.NotFound";
    public const string InvalidInput = "ProviderService.InvalidInput";
    public const string CategoryNotSupported = "ProviderService.CategoryNotSupported";
    public const string InvalidPhoto = "ProviderService.InvalidPhoto";
    public const string PhotoStorageUnavailable = "ProviderService.PhotoStorageUnavailable";
}

public sealed record ProviderLinkedPoiDto(
    long PoiId,
    string Name,
    string? Address,
    string Category,
    string? PrimaryImageUrl);

public sealed record ProviderWorkspaceProfileDto(
    long ProviderId,
    string BusinessName,
    string Category,
    string? ContactEmail,
    string? ContactPhone,
    IReadOnlyList<ProviderLinkedPoiDto> LinkedPois);

public sealed record ProviderManagedServiceDto(
    long Id,
    long? PoiId,
    string? PoiName,
    string Name,
    string Category,
    string? Description,
    decimal PriceAmount,
    string CurrencyCode,
    string PriceUnit,
    bool PriceIncludesTax,
    decimal? RefundableDepositAmount,
    int? Capacity,
    string AvailabilityStatus,
    string? CoverImageUrl,
    string? FulfilmentLocationLabel,
    string? PickupOrArrivalInstructions,
    string? CancellationPolicySummary,
    IReadOnlyDictionary<string, object?> Attributes,
    int FutureOpenSlotCount,
    DateTimeOffset LastUpdatedAtUtc,
    string PaymentPolicy = CommercialService.PaymentPolicyPayAtVenue,
    int? DepositPercent = null,
    bool PaymentChannelReady = false);

public sealed record SaveProviderCommercialServiceInput(
    long PoiId,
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
    IReadOnlyDictionary<string, object?>? Attributes);

public sealed record ProviderImageFile(
    Stream Content,
    long Length,
    string FileName,
    string ContentType);

public sealed record GetProviderWorkspaceProfileQuery
    : IRequest<Result<ProviderWorkspaceProfileDto>>;

public sealed record ListProviderManagedServicesQuery
    : IRequest<Result<IReadOnlyList<ProviderManagedServiceDto>>>;

public sealed record CreateProviderCommercialServiceCommand(SaveProviderCommercialServiceInput Input)
    : IRequest<Result<ProviderManagedServiceDto>>;

public sealed record UpdateProviderCommercialServiceCommand(long ServiceId, SaveProviderCommercialServiceInput Input)
    : IRequest<Result<ProviderManagedServiceDto>>;

public sealed record UploadProviderCommercialServiceCoverCommand(long ServiceId, ProviderImageFile Photo)
    : IRequest<Result<ProviderManagedServiceDto>>;