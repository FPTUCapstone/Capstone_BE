using System.Text.Encodings.Web;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Preferences.Common;

/// <summary>
/// The selectable interests come from the shared POI tag dictionary. The original English
/// keys remain stable aliases for their Vietnamese dictionary names.
/// </summary>
internal sealed class InterestOptionCatalog
{
    private readonly Dictionary<string, string> _byToken = new(StringComparer.Ordinal);

    private InterestOptionCatalog(IEnumerable<string> tagNames)
    {
        Options = tagNames
            .Select(name => new InterestOptionDto(
                CanonicalLegacyKey(name) ?? name,
                TravelerPreferenceKeys.InterestSourceTag,
                name))
            .OrderBy(option => option.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(option => option.Label, StringComparer.Ordinal)
            .ToArray();
        foreach (var option in Options)
        {
            _byToken.TryAdd(TravelerPreferenceScoring.NormalizePoiPreferenceToken(option.Key), option.Key);
            _byToken.TryAdd(TravelerPreferenceScoring.NormalizePoiPreferenceToken(option.Label!), option.Key);
        }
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
        && _byToken.TryGetValue(TravelerPreferenceScoring.NormalizePoiPreferenceToken(value), out var key)
            ? key
            : null;

    /// <summary>Preserves known legacy data on read even while a dictionary row is absent.</summary>
    public static string? CanonicalLegacyKey(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : TravelerPreferenceKeys.InterestKeys.FirstOrDefault(key =>
                key == TravelerPreferenceScoring.NormalizePoiPreferenceToken(value));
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