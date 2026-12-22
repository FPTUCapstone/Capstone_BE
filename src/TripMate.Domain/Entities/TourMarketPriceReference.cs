using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>
/// A verified external market price reference for a TripMate tour, recorded from another
/// tour-selling platform or agency (e.g., Klook, Traveloka, iVIVU, GetYourGuide, Vietravel)
/// so travelers can compare TripMate's price against external sellers transparently.
/// Maps commerce.TourMarketPriceReferences.
/// </summary>
public sealed class TourMarketPriceReference : BaseEntity
{
    public const int SourceNameMaxLength = 80;
    public const int ExternalTourTitleMaxLength = 250;
    public const int ExternalUrlMaxLength = 1000;
    public const int InclusionsSummaryMaxLength = 500;
    public const int NotesMaxLength = 500;
    public const int MinDurationDays = 1;
    public const int MaxDurationDays = 60;
    public const int MaxReferencesPerTour = 15;
    public const string AuditEntityName = "TourMarketPriceReference";
    public const string AuditActionCreate = "TOUR_MARKET_PRICE_CREATE";
    public const string AuditActionUpdate = "TOUR_MARKET_PRICE_UPDATE";
    public const string AuditActionDelete = "TOUR_MARKET_PRICE_DELETE";

    private TourMarketPriceReference()
    {
    }

    public long TourId { get; private set; }

    public Tour Tour { get; private set; } = null!;

    public string SourceName { get; private set; } = string.Empty;

    public string ExternalTourTitle { get; private set; } = string.Empty;

    public string ExternalUrl { get; private set; } = string.Empty;

    public decimal PriceVnd { get; private set; }

    public int DurationDays { get; private set; } = 1;

    public string? InclusionsSummary { get; private set; }

    public string? Notes { get; private set; }

    public DateTimeOffset ObservedAtUtc { get; private set; }

    public bool IsActive { get; private set; } = true;

    public long? CreatedByUserId { get; private set; }

    public long? UpdatedByUserId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static TourMarketPriceReference Create(
        Tour tour,
        string sourceName,
        string externalTourTitle,
        string externalUrl,
        decimal priceVnd,
        int durationDays,
        DateTimeOffset observedAtUtc,
        long? actorUserId,
        DateTimeOffset nowUtc,
        string? inclusionsSummary = null,
        string? notes = null,
        bool isActive = true)
    {
        ArgumentNullException.ThrowIfNull(tour);
        ValidateFields(sourceName, externalTourTitle, externalUrl, priceVnd, durationDays, inclusionsSummary, notes);
        if (actorUserId is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actorUserId));
        }

        DateTimeOffset utcNow = nowUtc.ToUniversalTime();
        return new TourMarketPriceReference
        {
            Tour = tour,
            TourId = tour.Id,
            SourceName = sourceName.Trim(),
            ExternalTourTitle = externalTourTitle.Trim(),
            ExternalUrl = externalUrl.Trim(),
            PriceVnd = decimal.Round(priceVnd, 2, MidpointRounding.AwayFromZero),
            DurationDays = durationDays,
            InclusionsSummary = NormalizeOptional(inclusionsSummary, InclusionsSummaryMaxLength, nameof(inclusionsSummary)),
            Notes = NormalizeOptional(notes, NotesMaxLength, nameof(notes)),
            ObservedAtUtc = observedAtUtc.ToUniversalTime(),
            IsActive = isActive,
            CreatedByUserId = actorUserId,
            UpdatedByUserId = actorUserId,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow,
        };
    }

    public void Update(
        string sourceName,
        string externalTourTitle,
        string externalUrl,
        decimal priceVnd,
        int durationDays,
        DateTimeOffset observedAtUtc,
        bool isActive,
        long? actorUserId,
        DateTimeOffset nowUtc,
        string? inclusionsSummary = null,
        string? notes = null)
    {
        ValidateFields(sourceName, externalTourTitle, externalUrl, priceVnd, durationDays, inclusionsSummary, notes);
        if (actorUserId is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actorUserId));
        }

        SourceName = sourceName.Trim();
        ExternalTourTitle = externalTourTitle.Trim();
        ExternalUrl = externalUrl.Trim();
        PriceVnd = decimal.Round(priceVnd, 2, MidpointRounding.AwayFromZero);
        DurationDays = durationDays;
        InclusionsSummary = NormalizeOptional(inclusionsSummary, InclusionsSummaryMaxLength, nameof(inclusionsSummary));
        Notes = NormalizeOptional(notes, NotesMaxLength, nameof(notes));
        ObservedAtUtc = observedAtUtc.ToUniversalTime();
        IsActive = isActive;
        UpdatedByUserId = actorUserId;
        UpdatedAtUtc = nowUtc.ToUniversalTime();
    }

    public static bool IsValidExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        string trimmed = url.Trim();
        if (trimmed.Length > ExternalUrlMaxLength)
        {
            return false;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed)
            && (parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            && !string.IsNullOrWhiteSpace(parsed.Host);
    }

    private static void ValidateFields(
        string sourceName,
        string externalTourTitle,
        string externalUrl,
        decimal priceVnd,
        int durationDays,
        string? inclusionsSummary,
        string? notes)
    {
        if (string.IsNullOrWhiteSpace(sourceName) || sourceName.Trim().Length > SourceNameMaxLength)
        {
            throw new ArgumentException("A valid source name is required.", nameof(sourceName));
        }

        if (string.IsNullOrWhiteSpace(externalTourTitle) || externalTourTitle.Trim().Length > ExternalTourTitleMaxLength)
        {
            throw new ArgumentException("A valid external tour title is required.", nameof(externalTourTitle));
        }

        if (!IsValidExternalUrl(externalUrl))
        {
            throw new ArgumentException("A valid http(s) external URL is required.", nameof(externalUrl));
        }

        if (priceVnd <= 0m || decimal.Truncate(priceVnd) != priceVnd)
        {
            throw new ArgumentOutOfRangeException(nameof(priceVnd), "Price must be a positive whole VND amount.");
        }

        if (durationDays < MinDurationDays || durationDays > MaxDurationDays)
        {
            throw new ArgumentOutOfRangeException(nameof(durationDays));
        }

        NormalizeOptional(inclusionsSummary, InclusionsSummaryMaxLength, nameof(inclusionsSummary));
        NormalizeOptional(notes, NotesMaxLength, nameof(notes));
    }

    private static string? NormalizeOptional(string? value, int maxLength, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException($"Value exceeds maximum length of {maxLength}.", paramName);
        }

        return trimmed;
    }
}