using System.Data.Common;
using System.Globalization;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Explore;

/// <param name="RecentlyVisited">
/// The traveler marked the place as already visited within the cooldown: it stays a match but comes after the
/// other matches.
/// </param>
internal sealed record DiscoveryMatch(string Reason, bool StyleMatch, decimal Score, bool RecentlyVisited = false);

internal sealed record DiscoveryPromotion(bool HasPreferences, IReadOnlyDictionary<long, DiscoveryMatch> Matches)
{
    internal static DiscoveryPromotion Empty { get; } = new(false, new Dictionary<long, DiscoveryMatch>());
}

internal sealed class DiscoveryRanker(
    IApplicationDbContext db,
    PersonalBehaviorFeatureAggregator behavior,
    PersonalizationRankingOptions options,
    IMemoryCache cache,
    IDateTimeProvider clock,
    ILogger? logger = null)
{
    internal async Task<DiscoveryPromotion> RankFromCandidatesAsync(
        IReadOnlyList<CachedPoiEntry> candidates, long travelerId, string? style,
        ExplorePoisQuery filters, CancellationToken ct)
    {
        var cacheable = !string.IsNullOrWhiteSpace(filters.City) && string.IsNullOrWhiteSpace(filters.Search)
            && !filters.CategoryId.HasValue && !filters.OpenNow && !filters.MaxDistanceKm.HasValue;
        var key = ("PoiDiscoveryPromotion.v3", travelerId, filters.City?.Trim(), style);
        if (cacheable && cache.TryGetValue<DiscoveryPromotion>(key, out var cached) && cached is not null)
        {
            return cached;
        }

        var json = await db.TravelerProfiles.AsNoTracking()
            .Where(p => p.UserId == travelerId).Select(p => p.InterestTagsJson).SingleOrDefaultAsync(ct);
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens(json);
        if (string.IsNullOrWhiteSpace(filters.City) || (tokens.Count == 0 && style is null))
        {
            var empty = new DiscoveryPromotion(tokens.Count > 0, new Dictionary<long, DiscoveryMatch>());
            if (cacheable) cache.Set(key, empty, TimeSpan.FromSeconds(30));
            return empty;
        }

        var aggregation = await behavior.AggregateAsync(travelerId,
            candidates.Select(p => p.Id).ToArray(), candidates.Select(p => p.CategoryId).Distinct().ToArray(), ct);
        var hasPreferences = tokens.Count > 0;
        var behaviorScorer = new PersonalBehaviorAffinityScorer(options);
        var baseScorer = new PersonalizationBaseScorer(options);
        var ranked = candidates.Select(p =>
        {
            var features = PersonalizationFeatureBuilder.Build(tokens, p.CategoryName, p.Tags, p.ScenicScore, p.PhotoRating);
            var affinity = behaviorScorer.Score(p.Id, p.CategoryId, aggregation);
            var styleMatch = MatchesStyle(style, p.CategoryName, p.Tags, p.ScenicScore, p.PhotoRating);
            var preferenceMatch = features.CategoryAffinity > 0 || features.TagAffinity > 0;
            var matchingTag = p.Tags.FirstOrDefault(tag => tokens.Contains(TravelerPreferenceScoring.NormalizePoiPreferenceToken(tag)));
            var reason = styleMatch ? StyleReason(style!, p.CategoryName, p.Tags, p.ScenicScore, p.PhotoRating) : preferenceMatch
                ? $"Phù hợp với sở thích {DisplayName(features.CategoryAffinity > 0 ? p.CategoryName : matchingTag ?? p.CategoryName)}" : hasPreferences && affinity > 0.5m
                ? "Phù hợp với lịch sử tương tác của bạn" : null;
            return new { p.Id, Reason = reason, Score = baseScorer.Score(features, affinity), Style = styleMatch };
        }).Where(p => p.Reason != null)
          .OrderByDescending(p => p.Style).ThenByDescending(p => p.Score).ThenBy(p => p.Id)
          .ToArray();
        var matchedIds = ranked.Select(p => p.Id).ToHashSet();
        var dismissed = await DismissedAsync(travelerId, matchedIds, ct);
        var recentlyVisited = await RecentlyVisitedAsync(travelerId, matchedIds, ct);
        var promotion = new DiscoveryPromotion(
            hasPreferences,
            ranked.Where(p => !dismissed.Contains(p.Id)).ToDictionary(p => p.Id,
                p => new DiscoveryMatch(p.Reason!, p.Style, p.Score, recentlyVisited.Contains(p.Id))));
        if (cacheable) cache.Set(key, promotion, TimeSpan.FromSeconds(30));
        return promotion;
    }

    /// <summary>
    /// Places the traveler said "Không quan tâm" to: the latest explicit like or dislike given from Explore or a
    /// POI detail page is a dislike. Signals derived from itineraries or navigation only weigh on the score.
    /// </summary>
    private Task<HashSet<long>> DismissedAsync(long travelerId, IReadOnlySet<long> matchedIds, CancellationToken ct) =>
        ReadOptionalAsync("RecommendationBehaviorEvents", travelerId, matchedIds, async () =>
        {
            var events = await db.RecommendationBehaviorEvents.AsNoTracking()
                .Where(e => e.TravelerUserId == travelerId
                    && (e.Source == RecommendationCaptureSource.Explore
                        || e.Source == RecommendationCaptureSource.PoiDetail)
                    && (e.EventType == RecommendationEventType.Like
                        || e.EventType == RecommendationEventType.Dislike))
                .Select(e => new { e.Id, e.PointOfInterestId, e.EventType, e.OccurredAtUtc })
                .ToListAsync(ct);
            return events
                .Where(e => matchedIds.Contains(e.PointOfInterestId))
                .GroupBy(e => e.PointOfInterestId)
                .Where(g => g.OrderByDescending(e => e.OccurredAtUtc).ThenByDescending(e => e.Id).First().EventType
                    == RecommendationEventType.Dislike)
                .Select(g => g.Key)
                .ToHashSet();
        });

    /// <summary>Places marked as already visited within the itinerary cooldown (D19), so they can rest.</summary>
    private Task<HashSet<long>> RecentlyVisitedAsync(long travelerId, IReadOnlySet<long> matchedIds, CancellationToken ct) =>
        ReadOptionalAsync("PoiVisitedMarks", travelerId, matchedIds, async () =>
        {
            var since = clock.UtcNow.AddDays(-options.VisitedStopCooldownDays);
            var marked = await db.PoiVisitedMarks.AsNoTracking()
                .Where(mark => mark.TravelerUserId == travelerId && mark.MarkedAtUtc >= since)
                .Select(mark => mark.PointOfInterestId)
                .ToListAsync(ct);
            return marked.Where(matchedIds.Contains).ToHashSet();
        });

    // Same rule as the itinerary ranking: the traveler-feedback tables may be missing until their migration is
    // applied, or the context may not expose them. The feed still works, without those signals.
    private async Task<HashSet<long>> ReadOptionalAsync(
        string table, long travelerId, IReadOnlySet<long> matchedIds, Func<Task<HashSet<long>>> read)
    {
        if (matchedIds.Count == 0) return [];
        try
        {
            return await read();
        }
        catch (Exception exception)
            when (exception is DbException or NotSupportedException && !db.IsDeadlock(exception))
        {
            logger?.LogWarning(
                exception, "discovery_signal_unavailable table={Table} traveler={TravelerUserId}", table, travelerId);
            return [];
        }
    }

    internal async Task<DiscoveryPromotion> RankAsync(
        IQueryable<PointOfInterest> query, long travelerId, string? style,
        ExplorePoisQuery filters, CancellationToken ct)
    {
        var cacheable = !string.IsNullOrWhiteSpace(filters.City) && string.IsNullOrWhiteSpace(filters.Search)
            && !filters.CategoryId.HasValue && !filters.OpenNow && !filters.MaxDistanceKm.HasValue;
        var key = ("PoiDiscoveryPromotion.v3", travelerId, filters.City?.Trim(), style);
        if (cacheable && cache.TryGetValue<DiscoveryPromotion>(key, out var cached) && cached is not null)
        {
            return cached;
        }
        var json = await db.TravelerProfiles.AsNoTracking()
            .Where(p => p.UserId == travelerId).Select(p => p.InterestTagsJson).SingleOrDefaultAsync(ct);
        var tokens = TravelerPreferenceScoring.ParsePreferenceTokens(json);
        if (string.IsNullOrWhiteSpace(filters.City) || (tokens.Count == 0 && style is null))
        {
            var empty = new DiscoveryPromotion(tokens.Count > 0, new Dictionary<long, DiscoveryMatch>());
            if (cacheable) cache.Set(key, empty, TimeSpan.FromSeconds(30));
            return empty;
        }

        var rows = await query.Select(p => new
        {
            p.Id,
            p.CategoryId,
            Category = p.Category.Name,
            p.Latitude,
            p.Longitude,
            Tags = p.PoiTags.Select(t => t.Tag.Name).ToArray(),
            p.ScenicScore,
            p.PhotoRating,
        }).ToArrayAsync(ct);
        if (filters.MaxDistanceKm.HasValue && filters.OriginLatitude.HasValue && filters.OriginLongitude.HasValue)
        {
            rows = rows.Where(p => DistanceKm(filters.OriginLatitude.Value, filters.OriginLongitude.Value,
                p.Latitude, p.Longitude) <= (double)filters.MaxDistanceKm.Value).ToArray();
        }
        var aggregation = await behavior.AggregateAsync(travelerId,
            rows.Select(p => p.Id).ToArray(), rows.Select(p => p.CategoryId).Distinct().ToArray(), ct);
        var hasPreferences = tokens.Count > 0;
        var behaviorScorer = new PersonalBehaviorAffinityScorer(options);
        var baseScorer = new PersonalizationBaseScorer(options);
        var ranked = rows.Select(p =>
        {
            var features = PersonalizationFeatureBuilder.Build(tokens, p.Category, p.Tags, p.ScenicScore, p.PhotoRating);
            var affinity = behaviorScorer.Score(p.Id, p.CategoryId, aggregation);
            var styleMatch = MatchesStyle(style, p.Category, p.Tags, p.ScenicScore, p.PhotoRating);
            var preferenceMatch = features.CategoryAffinity > 0 || features.TagAffinity > 0;
            var matchingTag = p.Tags.FirstOrDefault(tag => tokens.Contains(TravelerPreferenceScoring.NormalizePoiPreferenceToken(tag)));
            var reason = styleMatch ? StyleReason(style!, p.Category, p.Tags, p.ScenicScore, p.PhotoRating) : preferenceMatch
                ? $"Phù hợp với sở thích {DisplayName(features.CategoryAffinity > 0 ? p.Category : matchingTag ?? p.Category)}" : hasPreferences && affinity > 0.5m
                ? "Phù hợp với lịch sử tương tác của bạn" : null;
            return new { p.Id, Reason = reason, Score = baseScorer.Score(features, affinity), Style = styleMatch };
        }).Where(p => p.Reason != null)
          .OrderByDescending(p => p.Style).ThenByDescending(p => p.Score).ThenBy(p => p.Id)
          .ToArray();
        var promotion = new DiscoveryPromotion(
            hasPreferences,
            ranked.ToDictionary(p => p.Id, p => new DiscoveryMatch(p.Reason!, p.Style, p.Score)));
        if (cacheable) cache.Set(key, promotion, TimeSpan.FromSeconds(30));
        return promotion;
    }

    private static bool MatchesStyle(string? style, string category, string[] tags, decimal? scenic, decimal? photo)
    {
        var terms = style switch
        {
            "nature" => new[] { "nature", "natural attraction", "beach", "park", "mountain", "forest" },
            "culture" => ["culture", "museum", "history", "historical", "spiritual", "temple", "heritage", "architecture"],
            "food" => ["culinary", "food", "restaurant", "cafe", "food & drink"],
            "relax" => ["spa", "beach", "park", "relax", "relaxation", "resort"],
            _ => Array.Empty<string>(),
        };
        if (style == "photo") return photo >= 7 || tags.Select(TravelerPreferenceScoring.NormalizePoiPreferenceToken)
            .Any(t => t is "photography" or "chup anh" or "photo");
        if (style == "scenic")
        {
            var scenicTerms = new[] { "ngam canh", "phong canh", "scenic", "landmark", "view", "natural attraction",
                "nature", "heritage", "architecture", "sunrise", "ngam hoang hon", "sunset" };
            return scenic >= 7
                || tags.Select(TravelerPreferenceScoring.NormalizePoiPreferenceToken).Any(t => scenicTerms.Contains(t))
                || scenicTerms.Contains(TravelerPreferenceScoring.NormalizePoiPreferenceToken(category));
        }
        return new[] { category }.Concat(tags).Select(TravelerPreferenceScoring.NormalizePoiPreferenceToken)
            .Any(term => terms.Contains(term, StringComparer.Ordinal));
    }

    private static string DisplayName(string name) => TravelerPreferenceScoring.NormalizePoiPreferenceToken(name) switch
    {
        "nature" => "thiên nhiên",
        "natural attraction" => "tham quan thiên nhiên",
        "beach" => "biển",
        "culture" => "văn hóa",
        "museum" => "bảo tàng",
        "history" => "lịch sử",
        "heritage" => "di sản",
        "architecture" => "kiến trúc",
        "culinary" => "ẩm thực",
        "relaxation" => "thư giãn",
        "photography" => "chụp ảnh",
        _ => name,
    };

    private static string StyleReason(string style, string category, string[] tags, decimal? scenic, decimal? photo) => style switch
    {
        "nature" => "Phù hợp với phong cách khám phá thiên nhiên",
        "culture" => "Phù hợp với sở thích tìm hiểu văn hóa",
        "food" => "Phù hợp với hành trình khám phá ẩm thực",
        "photo" => photo >= 7
            ? $"Điểm chụp ảnh {photo?.ToString("0.#", CultureInfo.InvariantCulture)}/10"
            : "Có thẻ chụp ảnh",
        "relax" => "Phù hợp với nhu cầu thư giãn",
        _ => ScenicReason(category, tags, scenic),
    };

    private static string ScenicReason(string category, string[] tags, decimal? scenic)
    {
        if (scenic >= 7) return $"Điểm phong cảnh {scenic?.ToString("0.#", CultureInfo.InvariantCulture)}/10";
        var normalized = tags.Select(TravelerPreferenceScoring.NormalizePoiPreferenceToken).ToHashSet();
        if (normalized.Contains("ngam canh") || normalized.Contains("phong canh") ||
            normalized.Contains("scenic") || normalized.Contains("view"))
            return "Có thẻ ngắm cảnh";
        if (normalized.Contains("sunrise")) return "Có thẻ ngắm bình minh";
        if (normalized.Contains("ngam hoang hon") || normalized.Contains("sunset")) return "Có thẻ ngắm hoàng hôn";
        var kind = TravelerPreferenceScoring.NormalizePoiPreferenceToken(category);
        return kind switch
        {
            "nature" or "natural attraction" => "Thuộc nhóm tham quan thiên nhiên",
            "heritage" => "Thuộc nhóm di sản",
            "architecture" => "Thuộc nhóm kiến trúc",
            _ => "Có thẻ điểm tham quan nổi bật",
        };
    }

    private static double DistanceKm(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
    {
        const double r = Math.PI / 180;
        var a = Math.Pow(Math.Sin((double)(lat2 - lat1) * r / 2), 2)
            + Math.Cos((double)lat1 * r) * Math.Cos((double)lat2 * r)
            * Math.Pow(Math.Sin((double)(lon2 - lon1) * r / 2), 2);
        return 6371.0088 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}