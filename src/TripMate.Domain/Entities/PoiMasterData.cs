using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

public sealed record PoiOpeningHourValue(
    byte DayOfWeek,
    TimeOnly? OpenTime,
    TimeOnly? CloseTime,
    bool IsClosed);

/// <summary>The lunch break of one weekday (UC-52 batch D).</summary>
public sealed record PoiOpeningBreakValue(byte DayOfWeek, TimeOnly BreakStart, TimeOnly BreakEnd);

/// <summary>Camel-case request names of the editable POI master-data fields, used in change logs.</summary>
public static class PoiMasterDataFields
{
    public const string Name = "name";
    public const string CategoryId = "categoryId";
    public const string Latitude = "latitude";
    public const string Longitude = "longitude";
    public const string Address = "address";
    public const string Description = "description";
    public const string IndoorOutdoor = "indoorOutdoor";
    public const string AverageVisitDurationMinutes = "averageVisitDurationMinutes";
    public const string HasShelter = "hasShelter";
    public const string OpeningHours = "openingHours";
    public const string OpeningHoursStatus = "openingHoursStatus";
    public const string OpeningBreaks = "openingBreaks";
    public const string TagIds = "tagIds";
    public const string Photos = "photos";
}

/// <summary>
/// Normalized, validated snapshot of the editable master data of a point of interest. Build it
/// with <see cref="Normalize"/> so stored and requested values compare field by field.
/// </summary>
public sealed record PoiMasterData(
    string Name,
    int CategoryId,
    decimal Latitude,
    decimal Longitude,
    string? Address,
    string? Description,
    IndoorOutdoorType IndoorOutdoor,
    int AverageVisitDurationMinutes,
    bool HasShelter,
    IReadOnlyList<PoiOpeningHourValue> OpeningHours,
    IReadOnlyList<int> TagIds,
    OpeningHoursStatus OpeningHoursStatus = OpeningHoursStatus.Verified,
    IReadOnlyList<PoiOpeningBreakValue>? OpeningBreaks = null)
{
    public static PoiMasterData Normalize(
        string name,
        int categoryId,
        decimal latitude,
        decimal longitude,
        string? address,
        string? description,
        IndoorOutdoorType indoorOutdoor,
        int averageVisitDurationMinutes,
        bool hasShelter,
        IEnumerable<PoiOpeningHourValue> openingHours,
        IEnumerable<int> tagIds,
        OpeningHoursStatus openingHoursStatus = OpeningHoursStatus.Verified,
        IEnumerable<PoiOpeningBreakValue>? openingBreaks = null)
    {
        ArgumentNullException.ThrowIfNull(openingHours);
        ArgumentNullException.ThrowIfNull(tagIds);

        var normalizedName = NormalizeRequired(name, PointOfInterest.NameMaxLength, nameof(name));
        var normalizedAddress = NormalizeOptional(
            address,
            PointOfInterest.AddressMaxLength,
            nameof(address));
        var normalizedDescription = NormalizeOptional(
            description,
            PointOfInterest.DescriptionMaxLength,
            nameof(description));

        if (latitude is < -90 or > 90)
        {
            throw new ArgumentOutOfRangeException(nameof(latitude));
        }

        if (longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(nameof(longitude));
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

        var hours = openingHours.OrderBy(hour => hour.DayOfWeek).ToList();
        foreach (var hour in hours)
        {
            PoiOpeningHour.Validate(hour.DayOfWeek, hour.OpenTime, hour.CloseTime, hour.IsClosed);
        }

        if (hours.Select(hour => hour.DayOfWeek).Distinct().Count() != hours.Count)
        {
            throw new ArgumentException(
                "Only one opening-hours entry is allowed per day.",
                nameof(openingHours));
        }

        var breaks = (openingBreaks ?? []).OrderBy(pause => pause.DayOfWeek).ToList();
        if (breaks.Select(pause => pause.DayOfWeek).Distinct().Count() != breaks.Count)
        {
            throw new ArgumentException("Only one break is allowed per day.", nameof(openingBreaks));
        }

        foreach (var pause in breaks)
        {
            PoiOpeningBreak.Validate(pause.DayOfWeek, pause.BreakStart, pause.BreakEnd);
            var day = hours.SingleOrDefault(hour => hour.DayOfWeek == pause.DayOfWeek);
            if (day is not { IsClosed: false, OpenTime: { } open, CloseTime: { } close }
                || pause.BreakStart <= open
                || pause.BreakEnd >= close)
            {
                throw new ArgumentException(
                    "A break must lie strictly inside the opening hours of an open day.",
                    nameof(openingBreaks));
            }
        }

        return new PoiMasterData(
            normalizedName,
            categoryId,
            NormalizeCoordinate(latitude),
            NormalizeCoordinate(longitude),
            normalizedAddress,
            normalizedDescription,
            indoorOutdoor,
            averageVisitDurationMinutes,
            hasShelter,
            hours,
            tagIds.Distinct().Order().ToList(),
            openingHoursStatus,
            breaks);
    }

    /// <summary>Names of the fields whose normalized value differs, ordinal-sorted.</summary>
    public IReadOnlyList<string> ChangedFields(PoiMasterData requested)
    {
        ArgumentNullException.ThrowIfNull(requested);

        var changed = new List<string>();
        AddIf(changed, Name != requested.Name, PoiMasterDataFields.Name);
        AddIf(changed, CategoryId != requested.CategoryId, PoiMasterDataFields.CategoryId);
        AddIf(changed, Latitude != requested.Latitude, PoiMasterDataFields.Latitude);
        AddIf(changed, Longitude != requested.Longitude, PoiMasterDataFields.Longitude);
        AddIf(changed, Address != requested.Address, PoiMasterDataFields.Address);
        AddIf(changed, Description != requested.Description, PoiMasterDataFields.Description);
        AddIf(changed, IndoorOutdoor != requested.IndoorOutdoor, PoiMasterDataFields.IndoorOutdoor);
        AddIf(
            changed,
            AverageVisitDurationMinutes != requested.AverageVisitDurationMinutes,
            PoiMasterDataFields.AverageVisitDurationMinutes);
        AddIf(changed, HasShelter != requested.HasShelter, PoiMasterDataFields.HasShelter);
        AddIf(
            changed,
            !OpeningHours.SequenceEqual(requested.OpeningHours),
            PoiMasterDataFields.OpeningHours);
        AddIf(changed, !TagIds.SequenceEqual(requested.TagIds), PoiMasterDataFields.TagIds);
        AddIf(
            changed,
            OpeningHoursStatus != requested.OpeningHoursStatus,
            PoiMasterDataFields.OpeningHoursStatus);
        AddIf(
            changed,
            !(OpeningBreaks ?? []).SequenceEqual(requested.OpeningBreaks ?? []),
            PoiMasterDataFields.OpeningBreaks);

        changed.Sort(StringComparer.Ordinal);
        return changed;
    }

    /// <summary>True when coordinates, opening hours, breaks or category differ (they change planning).</summary>
    public bool IsPlanningAffecting(PoiMasterData requested)
    {
        ArgumentNullException.ThrowIfNull(requested);

        return Latitude != requested.Latitude
            || Longitude != requested.Longitude
            || CategoryId != requested.CategoryId
            || !OpeningHours.SequenceEqual(requested.OpeningHours)
            || !(OpeningBreaks ?? []).SequenceEqual(requested.OpeningBreaks ?? []);
    }

    private static void AddIf(List<string> changed, bool differs, string field)
    {
        if (differs)
        {
            changed.Add(field);
        }
    }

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