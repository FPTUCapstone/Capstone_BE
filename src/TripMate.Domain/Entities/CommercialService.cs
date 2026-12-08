using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

public sealed class CommercialService : BaseEntity
{
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 2_000;
    public const int AttributesJsonMaxLength = 1_000;
    public const int CurrencyCodeLength = 3;
    public const int CoverImageUrlMaxLength = 500;
    public const int FulfilmentLocationLabelMaxLength = 300;
    public const int PickupOrArrivalInstructionsMaxLength = 1_000;
    public const int CancellationPolicySummaryMaxLength = 500;

    public const string CategoryVehicle = "Vehicle";
    public const string CategoryHotel = "Hotel";
    public const string CategoryRestaurant = "Restaurant";
    public static readonly string[] AllowedCategories =
    [
        CategoryVehicle,
        CategoryHotel,
        CategoryRestaurant
    ];

    public const string AvailabilityAvailable = "Available";
    public const string AvailabilityUnavailable = "Unavailable";
    public const string PriceUnitPerDay = "PerDay";
    public const string PriceUnitPerNight = "PerNight";
    public const string PriceUnitPerItem = "PerItem";
    public const string PriceUnitPerPerson = "PerPerson";
    public static readonly string[] AllowedPriceUnits =
    [
        PriceUnitPerDay,
        PriceUnitPerNight,
        PriceUnitPerItem,
        PriceUnitPerPerson
    ];

    // TM-231 spec P1-P3: how the traveler pays once the provider accepts a request.
    public const string PaymentPolicyPayAtVenue = "PayAtVenue";
    public const string PaymentPolicyFull = "Full";
    public const string PaymentPolicyDeposit = "Deposit";
    public static readonly string[] AllowedPaymentPolicies =
    [
        PaymentPolicyPayAtVenue,
        PaymentPolicyFull,
        PaymentPolicyDeposit
    ];
    public const int MinDepositPercent = 10;
    public const int MaxDepositPercent = 90;

    private CommercialService()
    {
    }

    public long ProviderId { get; private set; }

    public ServiceProvider Provider { get; private set; } = null!;

    public string ServiceCategory { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public long? PoiId { get; private set; }

    public decimal PriceAmount { get; private set; }

    public string PriceUnit { get; private set; } = string.Empty;

    public int? Capacity { get; private set; }

    public string? AttributesJson { get; private set; }

    public string AvailabilityStatus { get; private set; } = AvailabilityAvailable;

    public string CurrencyCode { get; private set; } = "VND";

    public bool PriceIncludesTax { get; private set; }

    public decimal? RefundableDepositAmount { get; private set; }

    public string? CoverImageUrl { get; private set; }

    public string? FulfilmentLocationLabel { get; private set; }

    public string? PickupOrArrivalInstructions { get; private set; }

    public string? CancellationPolicySummary { get; private set; }

    public DateTimeOffset LastUpdatedAtUtc { get; private set; }

    public string PaymentPolicy { get; private set; } = PaymentPolicyPayAtVenue;

    /// <summary>Whole percent paid online for <see cref="PaymentPolicyDeposit"/>; null for every other policy.</summary>
    public int? DepositPercent { get; private set; }

    public bool RequiresOnlinePayment => PaymentPolicy is PaymentPolicyFull or PaymentPolicyDeposit;

    public static CommercialService Create(
        ServiceProvider provider,
        string serviceCategory,
        string name,
        decimal priceAmount,
        string priceUnit,
        string availabilityStatus,
        string currencyCode,
        bool priceIncludesTax,
        decimal? refundableDepositAmount,
        string? coverImageUrl,
        string? attributesJson,
        DateTimeOffset lastUpdatedAtUtc,
        string? description = null,
        long? poiId = null,
        int? capacity = null,
        string? fulfilmentLocationLabel = null,
        string? pickupOrArrivalInstructions = null,
        string? cancellationPolicySummary = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        if (!AllowedCategories.Contains(serviceCategory))
        {
            throw new ArgumentOutOfRangeException(nameof(serviceCategory));
        }

        if (!string.Equals(provider.ServiceCategory, serviceCategory, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Service category must match the provider category.",
                nameof(serviceCategory));
        }

        if (priceAmount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(priceAmount));
        }

        if (!AllowedPriceUnits.Contains(priceUnit))
        {
            throw new ArgumentOutOfRangeException(nameof(priceUnit));
        }

        if (availabilityStatus is not (AvailabilityAvailable or AvailabilityUnavailable))
        {
            throw new ArgumentOutOfRangeException(nameof(availabilityStatus));
        }

        if (!string.Equals(currencyCode, "VND", StringComparison.Ordinal))
        {
            throw new ArgumentOutOfRangeException(nameof(currencyCode));
        }

        if (refundableDepositAmount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(refundableDepositAmount));
        }

        if (poiId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(poiId));
        }

        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        return new CommercialService
        {
            Provider = provider,
            ServiceCategory = serviceCategory,
            Name = NormalizeRequired(name, NameMaxLength, nameof(name)),
            Description = NormalizeOptional(description, DescriptionMaxLength, nameof(description)),
            PoiId = poiId,
            PriceAmount = priceAmount,
            PriceUnit = priceUnit,
            Capacity = capacity,
            AttributesJson = NormalizeOptional(
                attributesJson,
                AttributesJsonMaxLength,
                nameof(attributesJson)),
            AvailabilityStatus = availabilityStatus,
            CurrencyCode = currencyCode,
            PriceIncludesTax = priceIncludesTax,
            RefundableDepositAmount = refundableDepositAmount,
            CoverImageUrl = NormalizeHttpsUrl(coverImageUrl, nameof(coverImageUrl)),
            FulfilmentLocationLabel = NormalizeOptional(
                fulfilmentLocationLabel,
                FulfilmentLocationLabelMaxLength,
                nameof(fulfilmentLocationLabel)),
            PickupOrArrivalInstructions = NormalizeOptional(
                pickupOrArrivalInstructions,
                PickupOrArrivalInstructionsMaxLength,
                nameof(pickupOrArrivalInstructions)),
            CancellationPolicySummary = NormalizeOptional(
                cancellationPolicySummary,
                CancellationPolicySummaryMaxLength,
                nameof(cancellationPolicySummary)),
            LastUpdatedAtUtc = lastUpdatedAtUtc.ToUniversalTime(),
        };
    }

    public void Update(
        string name,
        decimal priceAmount,
        string priceUnit,
        string availabilityStatus,
        bool priceIncludesTax,
        decimal? refundableDepositAmount,
        string? coverImageUrl,
        string? attributesJson,
        DateTimeOffset lastUpdatedAtUtc,
        string? description = null,
        long? poiId = null,
        int? capacity = null,
        string? fulfilmentLocationLabel = null,
        string? pickupOrArrivalInstructions = null,
        string? cancellationPolicySummary = null)
    {
        if (priceAmount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(priceAmount));
        }

        if (!AllowedPriceUnits.Contains(priceUnit))
        {
            throw new ArgumentOutOfRangeException(nameof(priceUnit));
        }

        if (availabilityStatus is not (AvailabilityAvailable or AvailabilityUnavailable))
        {
            throw new ArgumentOutOfRangeException(nameof(availabilityStatus));
        }

        if (refundableDepositAmount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(refundableDepositAmount));
        }

        if (poiId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(poiId));
        }

        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        Name = NormalizeRequired(name, NameMaxLength, nameof(name));
        Description = NormalizeOptional(description, DescriptionMaxLength, nameof(description));
        PoiId = poiId;
        PriceAmount = priceAmount;
        PriceUnit = priceUnit;
        Capacity = capacity;
        AttributesJson = NormalizeOptional(attributesJson, AttributesJsonMaxLength, nameof(attributesJson));
        AvailabilityStatus = availabilityStatus;
        PriceIncludesTax = priceIncludesTax;
        RefundableDepositAmount = refundableDepositAmount;
        CoverImageUrl = NormalizeHttpsUrl(coverImageUrl, nameof(coverImageUrl));
        FulfilmentLocationLabel = NormalizeOptional(
            fulfilmentLocationLabel,
            FulfilmentLocationLabelMaxLength,
            nameof(fulfilmentLocationLabel));
        PickupOrArrivalInstructions = NormalizeOptional(
            pickupOrArrivalInstructions,
            PickupOrArrivalInstructionsMaxLength,
            nameof(pickupOrArrivalInstructions));
        CancellationPolicySummary = NormalizeOptional(
            cancellationPolicySummary,
            CancellationPolicySummaryMaxLength,
            nameof(cancellationPolicySummary));
        LastUpdatedAtUtc = lastUpdatedAtUtc.ToUniversalTime();
    }

    public void SetCoverImageUrl(string? coverImageUrl, DateTimeOffset lastUpdatedAtUtc)
    {
        CoverImageUrl = NormalizeHttpsUrl(coverImageUrl, nameof(coverImageUrl));
        LastUpdatedAtUtc = lastUpdatedAtUtc.ToUniversalTime();
    }

    /// <summary>
    /// TM-231 B2: <see cref="PaymentPolicyDeposit"/> needs a whole percent in
    /// [<see cref="MinDepositPercent"/>, <see cref="MaxDepositPercent"/>]; every other policy needs none.
    /// Whether the provider's payment channel allows an online policy is checked by the caller.
    /// </summary>
    public void SetPaymentPolicy(string paymentPolicy, int? depositPercent, DateTimeOffset lastUpdatedAtUtc)
    {
        if (!AllowedPaymentPolicies.Contains(paymentPolicy, StringComparer.Ordinal))
        {
            throw new ArgumentOutOfRangeException(nameof(paymentPolicy));
        }

        if (!IsValidPaymentPolicy(paymentPolicy, depositPercent))
        {
            throw new ArgumentOutOfRangeException(nameof(depositPercent));
        }

        PaymentPolicy = paymentPolicy;
        DepositPercent = depositPercent;
        LastUpdatedAtUtc = lastUpdatedAtUtc.ToUniversalTime();
    }

    /// <summary>The single policy/percent rule, shared by the service and the booking snapshot (spec P3, B2, B3).</summary>
    public static bool IsValidPaymentPolicy(string paymentPolicy, int? depositPercent) =>
        paymentPolicy switch
        {
            PaymentPolicyDeposit => depositPercent is >= MinDepositPercent and <= MaxDepositPercent,
            PaymentPolicyFull or PaymentPolicyPayAtVenue => depositPercent is null,
            _ => false,
        };

    public void ReassignProvider(ServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!string.Equals(provider.ServiceCategory, ServiceCategory, StringComparison.Ordinal))
        {
            throw new ArgumentException("Service category must match the provider category.", nameof(provider));
        }

        Provider = provider;
        ProviderId = provider.Id;
    }

    private static string NormalizeRequired(string value, int maxLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Value is required.", parameterName);
        }

        var normalized = value.Trim();
        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"Value cannot exceed {maxLength} characters.", parameterName);
        }

        return normalized;
    }

    private static string? NormalizeOptional(string? value, int? maxLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (maxLength.HasValue && normalized.Length > maxLength.Value)
        {
            throw new ArgumentException($"Value cannot exceed {maxLength.Value} characters.", parameterName);
        }

        return normalized;
    }

    private static string? NormalizeHttpsUrl(string? value, string parameterName)
    {
        var normalized = NormalizeOptional(value, CoverImageUrlMaxLength, parameterName);
        if (normalized is null)
        {
            return null;
        }

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Value must be an absolute HTTPS URL.", parameterName);
        }

        return normalized;
    }
}