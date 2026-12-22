using System.Text.Encodings.Web;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Constants;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Preferences.Common;

/// <summary>
/// The selectable interests come from the shared POI tag dictionary, filtered to general
/// experience themes (granular dish/activity sub-tags and POI attribute tags stay in the
/// dictionary for POI matching but are not shown as separate traveler preference chips).
/// The original English keys remain stable aliases for their Vietnamese dictionary names,
/// and stored granular sub-tags roll up to their general parent key for backward compatibility.
/// </summary>
internal sealed class InterestOptionCatalog
{
    /// <summary>
    /// Granular POI sub-tags mapped to their general parent interest token (already normalized
    /// via <see cref="TravelerPreferenceScoring.NormalizePoiPreferenceToken"/>). Excluded from
    /// selectable preference options and folded into the parent key when read or submitted.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> GranularSubTagToParentToken =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Food, dishes, drinks, and meal styles -> Ẩm thực (culinary)
            ["banh mi"] = "culinary",
            ["banh xeo"] = "culinary",
            ["bun"] = "culinary",
            ["bun bo"] = "culinary",
            ["cao lau"] = "culinary",
            ["che"] = "culinary",
            ["com"] = "culinary",
            ["com hen"] = "culinary",
            ["hai san"] = "culinary",
            ["mi quang"] = "culinary",
            ["nem lui"] = "culinary",
            ["pho"] = "culinary",
            ["ca phe"] = "culinary",
            ["tra sua"] = "culinary",
            ["an vat"] = "culinary",
            ["an chay"] = "culinary",
            ["an trua"] = "culinary",
            ["an toi"] = "culinary",
            ["do ngot"] = "culinary",
            ["do uong"] = "culinary",
            ["nhau"] = "culinary",
            ["duong pho"] = "culinary",

            // Nature & outdoor sub-tags -> Thiên nhiên (nature)
            ["ngam binh minh"] = "nature",
            ["sunrise"] = "nature",
            ["ngam hoang hon"] = "nature",
            ["ngoai troi"] = "nature",
            ["da ngoai"] = "nature",
            ["di bo"] = "nature",

            // Adventure & water-activity sub-tags -> Phiêu lưu (adventure)
            ["cheo sup"] = "adventure",
            ["hoat dong duoi nuoc"] = "adventure",
            ["the thao"] = "adventure",

            // Culture sub-tags -> Văn hóa (culture)
            ["thu cong"] = "culture",
            ["am nhac"] = "culture",

            // Michelin is a restaurant award -> Ẩm thực (culinary)
            ["michelin"] = "culinary",

            // Indoor sub-tag -> Giải trí
            ["trong nha"] = "giai tri",
        };

    /// <summary>
    /// POI-only attribute, audience, and pricing tags that are not travel experience themes
    /// and therefore omitted from selectable traveler preference options.
    /// </summary>
    private static readonly HashSet<string> ExcludedAttributeTagTokens =
        new(StringComparer.Ordinal)
        {
            "dia phuong",
            "tham quan",
            "kham pha",
            "noi bat",
            "gia dinh",
            "cap doi",
            "nhom ban",
            "du lich mot minh",
            "tre em",
            "de tiep can",
            "mien phi",
            "tiet kiem",
            "sang trong",
            // Lodging classes describe where to sleep, not what to see.
            "khach san 2 sao",
            "khach san 3 sao",
            "khach san 4 sao",
            "khach san 5 sao",
            "can ho dich vu",
            "farmstay / glamping",
            "homestay",
            "hostel",
            "villa",
        };

    private readonly Dictionary<string, string> _byToken = new(StringComparer.Ordinal);

    // Scoring groups entertainment and adventure together. Selection must keep both tags independent.
    internal static string PreferenceToken(string value) =>
        PoiCategoryNames.Fold(value) == "giai tri"
            ? "giai tri"
            : TravelerPreferenceScoring.NormalizePoiPreferenceToken(value);

    internal static string GeneralInterestToken(string value)
    {
        var token = PreferenceToken(value);
        return ExcludedAttributeTagTokens.Contains(token)
            ? string.Empty
            : GranularSubTagToParentToken.GetValueOrDefault(token, token);
    }

    private InterestOptionCatalog(IEnumerable<string> tagNames)
    {
        Options = tagNames
            .Where(IsGeneralPreferenceTag)
            .Select(name => new InterestOptionDto(
                CanonicalLegacyKey(name) ?? name,
                TravelerPreferenceKeys.InterestSourceTag,
                name))
            .OrderBy(option => option.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(option => option.Label, StringComparer.Ordinal)
            .DistinctBy(option => PreferenceToken(option.Key), StringComparer.Ordinal)
            .ToArray();
        foreach (var option in Options)
        {
            _byToken.TryAdd(PreferenceToken(option.Key), option.Key);
            _byToken.TryAdd(PreferenceToken(option.Label!), option.Key);
        }

        foreach (var (subTagToken, parentToken) in GranularSubTagToParentToken)
        {
            if (_byToken.TryGetValue(parentToken, out var parentKey))
            {
                _byToken.TryAdd(subTagToken, parentKey);
            }
        }
    }

    private static bool IsGeneralPreferenceTag(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var normalized = PreferenceToken(name);
        return !GranularSubTagToParentToken.ContainsKey(normalized)
            && !ExcludedAttributeTagTokens.Contains(normalized);
    }

    public IReadOnlyList<InterestOptionDto> Options { get; }

    public static async Task<InterestOptionCatalog> LoadAsync(
        IApplicationDbContext dbContext,
        CancellationToken cancellationToken) =>
        new(await dbContext.Tags.AsNoTracking()
            .Select(tag => tag.Name)
            .ToArrayAsync(cancellationToken));

    /// <summary>Resolves only currently selectable dictionary values and their aliases.</summary>
    public string? Canonicalize(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && _byToken.TryGetValue(PreferenceToken(value), out var key)
            ? key
            : null;

    /// <summary>Preserves known legacy data on read even while a dictionary row is absent.</summary>
    public static string? CanonicalLegacyKey(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : TravelerPreferenceKeys.InterestKeys.FirstOrDefault(key =>
                key == PreferenceToken(value));
}

/// <summary>Serialization and mapping helpers shared by the UC-09 handlers.</summary>
internal static class TravelerPreferenceMapping
{
    private static readonly JsonSerializerOptions CompactJson = new()
    {
        // Keys are stored as written; relaxed escaping keeps non-ASCII tag names compact.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static TravelerPreferencesDto Empty { get; } = new(
        [],
        null,
        null,
        null,
        [],
        null);

    /// <summary>Serializes a key list; an empty list is stored as NULL (spec §5).</summary>
    public static string? SerializeKeys(IReadOnlyCollection<string> keys) =>
        keys.Count == 0 ? null : JsonSerializer.Serialize(keys, CompactJson);

    /// <summary>Parses a stored JSON array; null, blank or malformed JSON yields no values.</summary>
    public static IReadOnlyList<string> ParseKeys(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return (JsonSerializer.Deserialize<string?[]>(json) ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!)
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Builds the API representation from dictionary tags and preserves known legacy interests.
    /// Unknown interests and food keys are omitted.
    /// </summary>
    public static TravelerPreferencesDto ToDto(
        TravelerProfile? profile,
        InterestOptionCatalog catalog)
    {
        if (profile is null)
        {
            return Empty;
        }

        var interests = ParseKeys(profile.InterestTagsJson)
            .Select(value => catalog.Canonicalize(value) ?? InterestOptionCatalog.CanonicalLegacyKey(value))
            .Where(key => key is not null)
            .Select(key => key!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var food = ParseKeys(profile.FoodPreferencesJson)
            .Select(TravelerPreferenceKeys.CanonicalFoodKey)
            .Where(key => key is not null)
            .Select(key => key!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new TravelerPreferencesDto(
            interests,
            profile.PreferredTransportMode?.ToString(),
            profile.TravelPace?.ToString(),
            profile.RiskTolerance?.ToString(),
            food,
            profile.UpdatedAtUtc.ToUniversalTime());
    }
}

/// <summary>Access rule of UC-09: only an Active Traveler may read or write preferences.</summary>
internal static class TravelerPreferenceAccess
{
    public static Task<bool> IsActiveTravelerAsync(
        IApplicationDbContext dbContext,
        long userId,
        CancellationToken cancellationToken) =>
        dbContext.Users
            .AsNoTracking()
            .AnyAsync(
                user => user.Id == userId
                    && user.Role == UserRole.Traveler
                    && user.Status == AccountStatus.Active,
                cancellationToken);
}
