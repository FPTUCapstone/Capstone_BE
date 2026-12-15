using System.Text.Json;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Personalization;

/// <summary>
/// Factory sinh các tham số cá nhân hóa (PersonalParams) từ TravelerProfile và cấu hình PersonalizationOptions.
/// </summary>
public sealed class PersonalParamsFactory(
    IOptions<PersonalizationOptions>? options = null,
    ILogger<PersonalParamsFactory>? logger = null)
{
    private readonly PersonalizationOptions _options = options?.Value ?? new PersonalizationOptions();

    /// <summary>Pace the objective uses for this traveler: the saved one, or Moderate when none is saved.</summary>
    public static TravelerPace EffectivePace(TravelerProfile? profile) => profile?.TravelPace ?? TravelerPace.Moderate;

    /// <summary>Visit duration multiplier for this traveler's effective pace; 1.0 when the pace has no configured factor.</summary>
    public double VisitDurationFactor(TravelerProfile? profile) =>
        _options.VisitDurationFactor is not null
        && _options.VisitDurationFactor.TryGetValue(EffectivePace(profile), out var factor)
            ? factor
            : 1.0;

    public PersonalParams Create(TravelerProfile? profile)
    {
        var o = _options;
        var pace = EffectivePace(profile);
        if (!o.Pace.TryGetValue(pace, out var p))
        {
            p = o.Pace.TryGetValue(TravelerPace.Moderate, out var mod)
                ? mod
                : new PaceParams(LambdaPerMin: 0.015, MaxStopsPerDay: 5, MaxDailyEffort: 300, RestAfterMin: 120);
        }

        var riskScale = profile?.RiskTolerance switch
        {
            RiskToleranceLevel.Low => 0.7,
            RiskToleranceLevel.High => 1.2,
            _ => 1.0,
        };

        return new PersonalParams(
            LambdaPerMin: p.LambdaPerMin,
            Mu: o.Mu,
            MaxStopsPerDay: p.MaxStopsPerDay,
            MaxDailyEffort: (int)Math.Round(p.MaxDailyEffort * riskScale),
            RestAfterMin: p.RestAfterMin,
            MaxConsecutiveOutdoor: riskScale < 1.0 ? 2 : 3,
            SunriseFactor: 0.6, // Mặc định Normal (0.6) cho tới PR-05b
            GammaDefault: o.GammaDefault,
            GammaLoved: o.GammaLoved,
            LovedCategories: DeriveLovedCategories(profile?.InterestTagsJson, o.TagToCategory),
            RhoOutdoor: o.RhoOutdoor,
            RhoRest: o.RhoRest,
            RhoStops: o.RhoStops,
            RhoEffortPerHour: o.RhoEffortPerHour,
            ConfigVersion: o.Version);
    }

    private IReadOnlySet<string> DeriveLovedCategories(
        string? interestTagsJson,
        IReadOnlyDictionary<string, string[]> tagToCategory)
    {
        if (string.IsNullOrWhiteSpace(interestTagsJson) || tagToCategory.Count == 0)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var tags = JsonSerializer.Deserialize<string[]>(interestTagsJson);
            if (tags is null or { Length: 0 })
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            var loved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawTag in tags)
            {
                if (string.IsNullOrWhiteSpace(rawTag))
                {
                    continue;
                }

                var tag = TripMate.Domain.Constants.InterestTagAliases.ToKey(rawTag) ?? rawTag.Trim();
                if (tagToCategory.TryGetValue(tag, out var categories) && categories is not null)
                {
                    foreach (var category in categories)
                    {
                        if (!string.IsNullOrWhiteSpace(category))
                        {
                            loved.Add(TripMate.Domain.Constants.PoiCategoryNames.NormalizeToCanonical(category));
                        }
                    }
                }
            }

            return loved;
        }
        catch (JsonException ex)
        {
            // The saved interests are traveler preferences: log the failure, never the value.
            logger?.LogWarning("Failed to parse InterestTagsJson ({Length} characters): {Reason}", interestTagsJson.Length, ex.GetType().Name);
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}