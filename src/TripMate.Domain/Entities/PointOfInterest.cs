using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

public class PointOfInterest : BaseEntity
{
    public const int NameMaxLength = 200;
    public const int AddressMaxLength = 400;
    public const int SearchAliasesMaxLength = 500;
    public const int DescriptionMaxLength = 2_000;
    public const int SourceUrlMaxLength = 500;
    public const int CityMaxLength = 100;
    public const int PhoneNumberMaxLength = 30;
    public const int WebsiteUrlMaxLength = 500;
    public const int VisitTipsMaxLength = 1_000;
    public const int DefaultAverageVisitDurationMinutes = 60;

    private readonly List<PoiOpeningHour> _openingHours = [];
    private readonly List<PoiOpeningBreak> _openingBreaks = [];
    private readonly List<PoiOpeningException> _openingExceptions = [];
    private readonly List<PoiTag> _poiTags = [];

    private PointOfInterest()
    {
    }

    public int CategoryId { get; private set; }

    public PoiCategory Category { get; private set; } = null!;

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public decimal Latitude { get; private set; }

    public decimal Longitude { get; private set; }

    public string? Address { get; private set; }

    /// <summary>Other names travellers type for this place (brand, old name), separated by '|'.</summary>
    public string? SearchAliases { get; private set; }

    /// <summary>Explore filter area (TM-248); null when the POI has not been assigned to a supported city.</summary>
    public string? City { get; private set; }

    public IndoorOutdoorType IndoorOutdoor { get; private set; }
    public DateTimeOffset? IndoorOutdoorReviewedAtUtc { get; private set; }

    /// <summary>Whether <see cref="OpeningHours"/> are published or a TripMate estimate (UC-51/52 batch C).</summary>
    public OpeningHoursStatus OpeningHoursStatus { get; private set; } = OpeningHoursStatus.Verified;

    public decimal? ScenicScore { get; private set; }

    public decimal? PhotoRating { get; private set; }

    public int AverageVisitDurationMinutes { get; private set; }

    public bool HasShelter { get; private set; }

    public decimal? EstimatedVisitCost { get; private set; }

    public string? SourceUrl { get; private set; }

    public DateTimeOffset? VerifiedAtUtc { get; private set; }

    /// <summary>Tripadvisor (Terra) location id used to show its rating and reviews; null when not linked.</summary>
    public long? TripadvisorLocationId { get; private set; }

    /// <summary>Public phone number shown on the detail page; null when unknown.</summary>
    public string? PhoneNumber { get; private set; }

    /// <summary>Official website (absolute HTTP(S) URL) shown on the detail page; null when unknown.</summary>
    public string? WebsiteUrl { get; private set; }
    public string? GoogleMapsUrl { get; private set; }
    public string? GooglePlaceId { get; private set; }

    public bool UpdateGoogleMaps(string? link, string? placeId, DateTimeOffset updatedAtUtc)
    {
        if (Status != PointOfInterestStatus.Active) throw new InvalidOperationException("Inactive POI.");
        if (!PoiGoogleMaps.ValidLink(link)) throw new ArgumentException("Invalid Google Maps URL.", nameof(link));
        if (!PoiGoogleMaps.ValidPlaceId(placeId)) throw new ArgumentException("Invalid Google Place ID.", nameof(placeId));
        link = string.IsNullOrWhiteSpace(link) ? null : link.Trim();
        placeId = string.IsNullOrWhiteSpace(placeId) ? null : placeId.Trim();
        if (GoogleMapsUrl == link && GooglePlaceId == placeId) return false;
        GoogleMapsUrl = link;
        GooglePlaceId = placeId;
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
        return true;
    }

    /// <summary>Practical visiting tips (best time, parking, tickets) shown on the detail page; null when none.</summary>
    public string? VisitTips { get; private set; }

    public PointOfInterestStatus Status { get; private set; }

    public long? CreatedById { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public IReadOnlyCollection<PoiOpeningHour> OpeningHours => _openingHours.AsReadOnly();

    /// <summary>At most one lunch break per weekday (UC-52 batch D, B1).</summary>
    public IReadOnlyCollection<PoiOpeningBreak> OpeningBreaks => _openingBreaks.AsReadOnly();

    /// <summary>Special days; managed on their own, never through the master data (UC-52 batch D, B2).</summary>
    public IReadOnlyCollection<PoiOpeningException> OpeningExceptions => _openingExceptions.AsReadOnly();

    public IReadOnlyCollection<PoiTag> PoiTags => _poiTags.AsReadOnly();

    public static PointOfInterest Create(
        PoiCategory category,
        string name,
        decimal latitude,
        decimal longitude,
        long createdById,
        DateTimeOffset createdAtUtc,
        string? address = null,
        string? description = null,
        IndoorOutdoorType indoorOutdoor = IndoorOutdoorType.Outdoor,
        int averageVisitDurationMinutes = DefaultAverageVisitDurationMinutes,
        bool hasShelter = false,
        OpeningHoursStatus openingHoursStatus = OpeningHoursStatus.Verified)
    {
        ArgumentNullException.ThrowIfNull(category);

        var normalizedName = NormalizeRequired(name, NameMaxLength, nameof(name));
        var normalizedAddress = NormalizeOptional(address, AddressMaxLength, nameof(address));
        var normalizedDescription = NormalizeOptional(
            description,
            DescriptionMaxLength,
            nameof(description));

        if (latitude is < -90 or > 90)
        {
            throw new ArgumentOutOfRangeException(nameof(latitude));
        }

        if (longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(longitude));
        }

        if (createdById <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(createdById));
        }

        if (averageVisitDurationMinutes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(averageVisitDurationMinutes));
        }

        if (!Enum.IsDefined(indoorOutdoor))
        {
            throw new ArgumentOutOfRangeException(nameof(indoorOutdoor));
        }

        if (!Enum.IsDefined(openingHoursStatus))
        {
            throw new ArgumentOutOfRangeException(nameof(openingHoursStatus));
        }

        return new PointOfInterest
        {
            Category = category,
            Name = normalizedName,
            Latitude = NormalizeCoordinate(latitude),
            Longitude = NormalizeCoordinate(longitude),
            Address = normalizedAddress,
            Description = normalizedDescription,
            IndoorOutdoor = indoorOutdoor,
            AverageVisitDurationMinutes = averageVisitDurationMinutes,
            HasShelter = hasShelter,
            OpeningHoursStatus = openingHoursStatus,
            Status = PointOfInterestStatus.Active,
            CreatedById = createdById,
            CreatedAtUtc = createdAtUtc,
            UpdatedAtUtc = createdAtUtc,
        };
    }

    public bool TryDeactivate(DateTimeOffset occurredAtUtc)
    {
        if (Status == PointOfInterestStatus.Inactive)
        {
            return false;
        }

        Status = PointOfInterestStatus.Inactive;
        UpdatedAtUtc = occurredAtUtc.ToUniversalTime();
        return true;
    }

    public void AddOpeningHour(PoiOpeningHour openingHour)
    {
        ArgumentNullException.ThrowIfNull(openingHour);

        if (_openingHours.Any(existing => existing.DayOfWeek == openingHour.DayOfWeek))
        {
            throw new InvalidOperationException("Only one opening-hours entry is allowed per day.");
        }

        openingHour.AttachTo(this);
        _openingHours.Add(openingHour);
    }

    public void ReviewIndoorOutdoor(IndoorOutdoorType classification, DateTimeOffset reviewedAtUtc)
    {
        if (!Enum.IsDefined(classification))
        {
            throw new ArgumentOutOfRangeException(nameof(classification));
        }

        IndoorOutdoor = classification;
        IndoorOutdoorReviewedAtUtc = reviewedAtUtc.ToUniversalTime();
        UpdatedAtUtc = reviewedAtUtc.ToUniversalTime();
    }

    public void SetCity(string? city)
    {
        City = NormalizeOptional(city, CityMaxLength, nameof(city));
    }

    /// <summary>
    /// Replaces the public contact details. Blank values clear a field. The phone keeps the digits and the
    /// usual separators (+, space, dot, dash, parentheses) and needs 6 to 15 digits; the website must be an
    /// absolute HTTP(S) URL. Returns false when nothing changed, so callers can skip the audit row.
    /// </summary>
    public bool UpdateContact(string? phoneNumber, string? websiteUrl, DateTimeOffset updatedAtUtc)
    {
        if (Status != PointOfInterestStatus.Active)
        {
            throw new InvalidOperationException("An inactive point of interest cannot be updated.");
        }

        var phone = NormalizePhoneNumber(phoneNumber);
        var website = NormalizeWebsiteUrl(websiteUrl);
        if (phone == PhoneNumber && website == WebsiteUrl)
        {
            return false;
        }

        PhoneNumber = phone;
        WebsiteUrl = website;
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
        return true;
    }

    public static string? NormalizePhoneNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var digits = normalized.Count(char.IsAsciiDigit);
        if (normalized.Length > PhoneNumberMaxLength
            || digits is < 6 or > 15
            || normalized.Any(character => !char.IsAsciiDigit(character) && !"+ .-()".Contains(character))
            || normalized.IndexOf('+', 1) >= 0)
        {
            throw new ArgumentException("Phone number is invalid.", nameof(value));
        }

        return normalized;
    }

    public static string? NormalizeWebsiteUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > WebsiteUrlMaxLength
            || !Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ArgumentException("Website must be an absolute HTTP(S) URL.", nameof(value));
        }

        return normalized;
    }

    /// <summary>
    /// Replaces the practical visiting tips. Blank text clears them. Line breaks are kept (normalised to LF,
    /// at most one blank line in a row); other control characters are rejected. Returns false when nothing
    /// changed, so callers can skip the audit row.
    /// </summary>
    public bool UpdateVisitTips(string? visitTips, DateTimeOffset updatedAtUtc)
    {
        if (Status != PointOfInterestStatus.Active)
        {
            throw new InvalidOperationException("An inactive point of interest cannot be updated.");
        }

        var tips = NormalizeVisitTips(visitTips);
        if (tips == VisitTips)
        {
            return false;
        }

        VisitTips = tips;
        UpdatedAtUtc = updatedAtUtc.ToUniversalTime();
        return true;
    }

    public static string? NormalizeVisitTips(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var lines = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim());
        var kept = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0))
            {
                continue;
            }

            kept.Add(line);
        }

        var normalized = string.Join('\n', kept).TrimEnd();
        if (normalized.Length > VisitTipsMaxLength
            || normalized.Any(character => char.IsControl(character) && character != '\n'))
        {
            throw new ArgumentException(
                $"Visit tips must be {VisitTipsMaxLength} characters or fewer without control characters.",
                nameof(value));
        }

        return normalized;
    }

    public void LinkTripadvisorLocation(long? locationId)
    {
        if (locationId is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(locationId));
        }

        TripadvisorLocationId = locationId;
    }

    public void SetSearchAliases(string? aliases) =>
        SearchAliases = NormalizeOptional(aliases, SearchAliasesMaxLength, nameof(aliases));

    public void ConfigurePlanningMetadata(
        decimal? estimatedVisitCost,
        string sourceUrl,
        DateTimeOffset verifiedAtUtc)
    {
        if (estimatedVisitCost is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(estimatedVisitCost));
        }

        var normalizedSourceUrl = NormalizeRequired(
            sourceUrl,
            SourceUrlMaxLength,
            nameof(sourceUrl));
        if (!Uri.TryCreate(normalizedSourceUrl, UriKind.Absolute, out var sourceUri)
            || (sourceUri.Scheme != Uri.UriSchemeHttp && sourceUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Source URL must be an absolute HTTP(S) URL.", nameof(sourceUrl));
        }

        EstimatedVisitCost = estimatedVisitCost;
        SourceUrl = normalizedSourceUrl;
        VerifiedAtUtc = verifiedAtUtc.ToUniversalTime();
    }

    public void AddTag(Tag tag)
    {
        ArgumentNullException.ThrowIfNull(tag);

        var alreadyAdded = _poiTags.Any(mapping =>
            ReferenceEquals(mapping.Tag, tag)
            || (tag.Id != 0 && mapping.TagId == tag.Id));

        if (!alreadyAdded)
        {
            _poiTags.Add(PoiTag.Create(this, tag));
        }
    }

    /// <summary>
    /// Snapshot of the stored master data. It is built without re-validating, so reading a legacy
    /// row never throws; ordering matches <see cref="PoiMasterData.Normalize"/>.
    /// </summary>
    public PoiMasterData ToMasterData() =>
        new(
            Name,
            CategoryId != 0 ? CategoryId : Category.Id,
            Latitude,
            Longitude,
            Address,
            Description,
            IndoorOutdoor,
            AverageVisitDurationMinutes,
            HasShelter,
            _openingHours
                .OrderBy(hour => hour.DayOfWeek)
                .Select(hour => new PoiOpeningHourValue(
                    hour.DayOfWeek,
                    hour.OpenTime,
                    hour.CloseTime,
                    hour.IsClosed))
                .ToList(),
            _poiTags.Select(ResolveTagId).Distinct().Order().ToList(),
            OpeningHoursStatus,
            _openingBreaks
                .OrderBy(pause => pause.DayOfWeek)
                .Select(pause => new PoiOpeningBreakValue(pause.DayOfWeek, pause.BreakStart, pause.BreakEnd))
                .ToList());

    /// <summary>
    /// Applies validated master data. Child rows are reconciled in place by key (opening hours by
    /// day, tags by tag id): existing rows are updated, missing ones added and absent ones removed,
    /// so a composite key is never removed and re-added in the same save.
    /// </summary>
    public void ApplyMasterData(
        PoiMasterData data,
        PoiCategory category,
        IReadOnlyCollection<Tag> tags,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(tags);

        if (Status != PointOfInterestStatus.Active)
        {
            throw new InvalidOperationException("An inactive point of interest cannot be updated.");
        }

        var normalized = PoiMasterData.Normalize(
            data.Name,
            data.CategoryId,
            data.Latitude,
            data.Longitude,
            data.Address,
            data.Description,
            data.IndoorOutdoor,
            data.AverageVisitDurationMinutes,
            data.HasShelter,
            data.OpeningHours,
            data.TagIds,
            data.OpeningHoursStatus,
            data.OpeningBreaks);

        if (category.Id != normalized.CategoryId)
        {
            throw new ArgumentException("Category does not match the requested category id.", nameof(category));
        }

        var suppliedTagIds = tags.Select(tag => tag.Id).Distinct().Order().ToList();
        if (!suppliedTagIds.SequenceEqual(normalized.TagIds))
        {
            throw new ArgumentException("Tags do not match the requested tag ids.", nameof(tags));
        }

        var indoorOutdoorChanged = IndoorOutdoor != normalized.IndoorOutdoor;

        Name = normalized.Name;
        Category = category;
        CategoryId = category.Id;
        Latitude = normalized.Latitude;
        Longitude = normalized.Longitude;
        Address = normalized.Address;
        Description = normalized.Description;
        AverageVisitDurationMinutes = normalized.AverageVisitDurationMinutes;
        HasShelter = normalized.HasShelter;
        OpeningHoursStatus = normalized.OpeningHoursStatus;

        if (indoorOutdoorChanged)
        {
            ReviewIndoorOutdoor(normalized.IndoorOutdoor, nowUtc);
        }

        ReconcileOpeningHours(normalized.OpeningHours);
        ReconcileOpeningBreaks(normalized.OpeningBreaks ?? []);
        ReconcileTags(normalized.TagIds, tags);

        UpdatedAtUtc = nowUtc.ToUniversalTime();
    }

    private void ReconcileOpeningHours(IReadOnlyList<PoiOpeningHourValue> requested)
    {
        var requestedDays = requested.Select(hour => hour.DayOfWeek).ToHashSet();
        _openingHours.RemoveAll(existing => !requestedDays.Contains(existing.DayOfWeek));

        foreach (var value in requested)
        {
            var existing = _openingHours.SingleOrDefault(hour => hour.DayOfWeek == value.DayOfWeek);
            if (existing is null)
            {
                AddOpeningHour(PoiOpeningHour.Create(
                    value.DayOfWeek,
                    value.OpenTime,
                    value.CloseTime,
                    value.IsClosed));
            }
            else
            {
                existing.Update(value.OpenTime, value.CloseTime, value.IsClosed);
            }
        }
    }

    private void ReconcileOpeningBreaks(IReadOnlyList<PoiOpeningBreakValue> requested)
    {
        var requestedDays = requested.Select(pause => pause.DayOfWeek).ToHashSet();
        _openingBreaks.RemoveAll(existing => !requestedDays.Contains(existing.DayOfWeek));

        foreach (var value in requested)
        {
            var existing = _openingBreaks.SingleOrDefault(pause => pause.DayOfWeek == value.DayOfWeek);
            if (existing is null)
            {
                AddOpeningBreak(PoiOpeningBreak.Create(value.DayOfWeek, value.BreakStart, value.BreakEnd));
            }
            else
            {
                existing.Update(value.BreakStart, value.BreakEnd);
            }
        }
    }

    /// <summary>Adds a weekday break; the master data checks it lies inside that day's hours.</summary>
    public void AddOpeningBreak(PoiOpeningBreak openingBreak)
    {
        ArgumentNullException.ThrowIfNull(openingBreak);

        if (_openingBreaks.Any(existing => existing.DayOfWeek == openingBreak.DayOfWeek))
        {
            throw new InvalidOperationException("Only one break is allowed per day.");
        }

        openingBreak.AttachTo(this);
        _openingBreaks.Add(openingBreak);
    }

    /// <summary>
    /// The open intervals on a local date by <see cref="PoiOpeningCalendar"/>: a special day wins, otherwise the
    /// weekday hours split by the break. Null when nothing is known. Needs the hours, breaks and special days loaded.
    /// </summary>
    public OpeningIntervals? OpeningIntervalsOn(DateOnly date)
    {
        var dayOfWeek = (byte)date.DayOfWeek;
        var special = _openingExceptions.FirstOrDefault(exception => exception.Date == date);
        var weekday = _openingHours.FirstOrDefault(hours => hours.DayOfWeek == dayOfWeek);
        var pause = _openingBreaks.FirstOrDefault(item => item.DayOfWeek == dayOfWeek);
        return PoiOpeningCalendar.IntervalsOn(
            weekday is null ? null : new OpeningDay(weekday.IsClosed, weekday.OpenTime, weekday.CloseTime),
            pause is null ? null : (pause.BreakStart, pause.BreakEnd),
            special?.ToOpeningDay());
    }

    private void ReconcileTags(IReadOnlyList<int> requestedTagIds, IReadOnlyCollection<Tag> tags)
    {
        var requestedSet = requestedTagIds.ToHashSet();
        _poiTags.RemoveAll(existing => !requestedSet.Contains(ResolveTagId(existing)));

        var existingIds = _poiTags.Select(ResolveTagId).ToHashSet();
        foreach (var tag in tags.Where(tag => !existingIds.Contains(tag.Id)))
        {
            AddTag(tag);
        }
    }

    // PoiTag.Create only sets the Tag navigation and EF fills TagId in later; rows read without
    // the Tag navigation have only TagId. Use whichever is present.
    private static int ResolveTagId(PoiTag mapping) =>
        mapping.TagId != 0 ? mapping.TagId : mapping.Tag.Id;

    private static decimal NormalizeCoordinate(decimal value) =>
        Math.Round(value, 6, MidpointRounding.AwayFromZero);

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

    private static string? NormalizeOptional(string? value, int maxLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"Value cannot exceed {maxLength} characters.", parameterName);
        }

        return normalized;
    }
}