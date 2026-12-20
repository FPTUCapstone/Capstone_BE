using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.TripReviews.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Explore;

internal sealed record PoiReviewStat(decimal Average, int Count);

internal sealed record PoiReviewSnapshot(
    IReadOnlyDictionary<long, PoiReviewStat> ByPoi,
    double GlobalMeanRating,
    IReadOnlySet<long> ConflictingLegacyPoiIds);

internal sealed record CachedOpeningHour(
    byte DayOfWeek,
    TimeOnly? OpenTime,
    TimeOnly? CloseTime,
    bool IsClosed);

internal sealed record CachedPoiEntry(
    long Id,
    string Name,
    string LowerName,
    string NormalizedName,
    string[] NameLowerWords,
    string[] NameAsciiWords,
    int CategoryId,
    string CategoryName,
    string LowerCategory,
    string NormalizedCategory,
    string[] CategoryLowerWords,
    string[] CategoryAsciiWords,
    string? Address,
    string LowerAddress,
    string NormalizedAddress,
    string[] AddressLowerWords,
    string[] AddressAsciiWords,
    string? City,
    decimal Latitude,
    decimal Longitude,
    IndoorOutdoorType IndoorOutdoor,
    int AverageVisitDurationMinutes,
    bool HasShelter,
    decimal? EstimatedVisitCost,
    DateTimeOffset? VerifiedAtUtc,
    decimal? ScenicScore,
    decimal? PhotoRating,
    string[] Tags,
    string[] TagLowerWords,
    string[] TagAsciiWords,
    string? ThumbnailUrl,
    CachedOpeningHour[] OpeningHours,
    string[] LowerKnownAs,
    string[] AsciiKnownAs)
{
    internal bool HasOpeningHours => OpeningHours.Length > 0;

    internal CachedOpeningHour? GetOpeningHour(byte dayOfWeek)
    {
        foreach (var hour in OpeningHours)
        {
            if (hour.DayOfWeek == dayOfWeek)
            {
                return hour;
            }
        }

        return null;
    }

    internal bool IsOpenAt(byte dayOfWeek, TimeOnly time)
    {
        var today = GetOpeningHour(dayOfWeek);
        return today is not null
            && !today.IsClosed
            && today.OpenTime <= time
            && time < today.CloseTime;
    }
}

internal static class PoiCatalogCache
{
    internal const string ReviewStatsKey = "ExplorePois.ReviewStats.v2";
    internal const string ActiveCatalogKey = "ExplorePois.ActiveCatalog.v2";
    internal const string CitiesKey = "ExplorePois.Cities.v1";
    internal const string CategoriesKey = "ExplorePois.Categories.v1";

    private static readonly SemaphoreSlim ActiveCatalogLock = new(1, 1);
    private static readonly SemaphoreSlim ReviewStatsLock = new(1, 1);
    internal static readonly SemaphoreSlim CitiesLock = new(1, 1);
    internal static readonly SemaphoreSlim CategoriesLock = new(1, 1);

    internal static bool TryGetCachedActiveCatalog(
        IMemoryCache? cache,
        out IReadOnlyList<CachedPoiEntry> catalog)
    {
        if (cache is not null
            && cache.TryGetValue<IReadOnlyList<CachedPoiEntry>>(ActiveCatalogKey, out var cached)
            && cached is not null)
        {
            catalog = cached;
            return true;
        }

        catalog = [];
        return false;
    }

    internal static void Invalidate(IMemoryCache? cache)
    {
        if (cache is null)
        {
            return;
        }

        cache.Remove(ActiveCatalogKey);
        cache.Remove(ReviewStatsKey);
        cache.Remove(CitiesKey);
        cache.Remove(CategoriesKey);
    }

    internal static async Task<PoiReviewSnapshot> GetReviewStatsAsync(
        IApplicationDbContext dbContext,
        IMemoryCache? cache,
        CancellationToken cancellationToken)
    {
        if (cache is not null && cache.TryGetValue<PoiReviewSnapshot>(ReviewStatsKey, out var cached) && cached is not null)
        {
            return cached;
        }

        if (cache is null)
        {
            return await LoadReviewStatsAsync(dbContext, cancellationToken);
        }

        await ReviewStatsLock.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue<PoiReviewSnapshot>(ReviewStatsKey, out cached) && cached is not null)
            {
                return cached;
            }

            var snapshot = await LoadReviewStatsAsync(dbContext, cancellationToken);
            cache.Set(ReviewStatsKey, snapshot, TimeSpan.FromSeconds(60));
            return snapshot;
        }
        finally
        {
            ReviewStatsLock.Release();
        }
    }

    internal static async Task<IReadOnlyList<CachedPoiEntry>> GetActiveCatalogAsync(
        IApplicationDbContext dbContext,
        IMemoryCache? cache,
        CancellationToken cancellationToken)
    {
        if (TryGetCachedActiveCatalog(cache, out var cached))
        {
            return cached;
        }

        if (cache is null)
        {
            return await LoadActiveCatalogAsync(dbContext, cancellationToken);
        }

        await ActiveCatalogLock.WaitAsync(cancellationToken);
        try
        {
            if (TryGetCachedActiveCatalog(cache, out cached))
            {
                return cached;
            }

            var entries = await LoadActiveCatalogAsync(dbContext, cancellationToken);
            cache.Set(ActiveCatalogKey, entries, TimeSpan.FromMinutes(3));
            return entries;
        }
        finally
        {
            ActiveCatalogLock.Release();
        }
    }

    internal static string NormalizeSearch(string? input) => PoiSearchMatcher.NormalizeAscii(input);

    private static async Task<PoiReviewSnapshot> LoadReviewStatsAsync(
        IApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var rows = await TripReviewAggregateReader.QueryPoiReviews(dbContext)
            .GroupBy(r => r.TargetId)
            .Select(g => new
            {
                TargetId = g.Key,
                Sum = g.Sum(r => (decimal)r.Rating),
                Count = g.Count(),
            })
            .ToListAsync(cancellationToken);

        var conflictingIds = await TripReviewAggregateReader
            .QueryConflictingLegacyPoiTargetIds(dbContext)
            .ToListAsync(cancellationToken);

        var byPoi = new Dictionary<long, PoiReviewStat>(rows.Count);
        decimal totalSum = 0m;
        long totalCount = 0;

        foreach (var row in rows)
        {
            if (row.Count <= 0)
            {
                continue;
            }

            byPoi[row.TargetId] = new PoiReviewStat(row.Sum / row.Count, row.Count);
            totalSum += row.Sum;
            totalCount += row.Count;
        }

        var globalMean = totalCount > 0 ? (double)(totalSum / totalCount) : 0.0;
        return new PoiReviewSnapshot(byPoi, globalMean, conflictingIds.ToHashSet());
    }

    private static async Task<IReadOnlyList<CachedPoiEntry>> LoadActiveCatalogAsync(
        IApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var pois = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(p => p.Status == PointOfInterestStatus.Active)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.CategoryId,
                CategoryName = p.Category.Name,
                p.Address,
                p.SearchAliases,
                p.City,
                p.Latitude,
                p.Longitude,
                p.IndoorOutdoor,
                p.AverageVisitDurationMinutes,
                p.HasShelter,
                p.EstimatedVisitCost,
                p.VerifiedAtUtc,
                p.ScenicScore,
                p.PhotoRating,
            })
            .ToListAsync(cancellationToken);

        var tagRows = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(p => p.Status == PointOfInterestStatus.Active)
            .SelectMany(p => p.PoiTags.Select(t => new { p.Id, TagName = t.Tag.Name }))
            .ToListAsync(cancellationToken);

        var photoRows = await (
            from ph in dbContext.PoiPhotos.AsNoTracking()
            join p in dbContext.PointsOfInterest.AsNoTracking()
                on ph.PointOfInterestId equals p.Id
            where p.Status == PointOfInterestStatus.Active
            select new
            {
                ph.PointOfInterestId,
                ph.SortOrder,
                ph.Id,
                ph.Url,
            })
            .ToListAsync(cancellationToken);

        var hourRows = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(p => p.Status == PointOfInterestStatus.Active)
            .SelectMany(p => p.OpeningHours.Select(h => new
            {
                p.Id,
                h.DayOfWeek,
                h.OpenTime,
                h.CloseTime,
                h.IsClosed,
            }))
            .ToListAsync(cancellationToken);

        var tagsByPoi = tagRows
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.Select(x => x.TagName).ToArray());

        var thumbnailByPoi = photoRows
            .GroupBy(ph => ph.PointOfInterestId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(ph => ph.SortOrder).ThenBy(ph => ph.Id).Select(ph => ph.Url).FirstOrDefault());

        var hoursByPoi = hourRows
            .GroupBy(h => h.Id)
            .ToDictionary(
                g => g.Key,
                g => g.Select(h => new CachedOpeningHour(h.DayOfWeek, h.OpenTime, h.CloseTime, h.IsClosed)).ToArray());

        var entries = new List<CachedPoiEntry>(pois.Count);
        foreach (var p in pois)
        {
            var lowerName = PoiSearchMatcher.NormalizeLower(p.Name);
            var normalizedName = PoiSearchMatcher.NormalizeAscii(p.Name);

            var categoryAlias = PoiSearchMatcher.GetVietnameseCategoryAliases(p.CategoryName);
            var categorySearchSource = string.IsNullOrEmpty(categoryAlias)
                ? p.CategoryName
                : $"{p.CategoryName} {categoryAlias}";
            var lowerCategory = PoiSearchMatcher.NormalizeLower(categorySearchSource);
            var normalizedCategory = PoiSearchMatcher.NormalizeAscii(categorySearchSource);

            var lowerAddress = PoiSearchMatcher.NormalizeLower(p.Address);
            var normalizedAddress = PoiSearchMatcher.NormalizeAscii(p.Address);

            var tags = tagsByPoi.GetValueOrDefault(p.Id) ?? [];
            var tagLowerWords = tags.Length == 0
                ? []
                : PoiSearchMatcher.Tokenize(PoiSearchMatcher.NormalizeLower(string.Join(' ', tags)));
            var tagAsciiWords = tags.Length == 0
                ? []
                : PoiSearchMatcher.Tokenize(PoiSearchMatcher.NormalizeAscii(string.Join(' ', tags)));

            // The name first, then the other names, each without spaces and punctuation.
            var knownAs = new[] { p.Name }
                .Concat((p.SearchAliases ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries))
                .ToArray();

            entries.Add(new CachedPoiEntry(
                p.Id,
                p.Name,
                lowerName,
                normalizedName,
                PoiSearchMatcher.Tokenize(lowerName),
                PoiSearchMatcher.Tokenize(normalizedName),
                p.CategoryId,
                p.CategoryName,
                lowerCategory,
                normalizedCategory,
                PoiSearchMatcher.Tokenize(lowerCategory),
                PoiSearchMatcher.Tokenize(normalizedCategory),
                p.Address,
                lowerAddress,
                normalizedAddress,
                PoiSearchMatcher.Tokenize(lowerAddress),
                PoiSearchMatcher.Tokenize(normalizedAddress),
                p.City,
                p.Latitude,
                p.Longitude,
                p.IndoorOutdoor,
                p.AverageVisitDurationMinutes,
                p.HasShelter,
                p.EstimatedVisitCost,
                p.VerifiedAtUtc,
                p.ScenicScore,
                p.PhotoRating,
                tags,
                tagLowerWords,
                tagAsciiWords,
                thumbnailByPoi.GetValueOrDefault(p.Id),
                hoursByPoi.GetValueOrDefault(p.Id) ?? [],
                knownAs.Select(name => PoiSearchMatcher.Compact(PoiSearchMatcher.NormalizeLower(name))).ToArray(),
                knownAs.Select(name => PoiSearchMatcher.Compact(PoiSearchMatcher.NormalizeAscii(name))).ToArray()));
        }

        return entries;
    }
}