using System.Globalization;
using System.Text;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.TripReviews.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Explore;

internal sealed record PoiReviewStat(decimal Average, int Count);

internal sealed record PoiReviewSnapshot(
    IReadOnlyDictionary<long, PoiReviewStat> ByPoi,
    double GlobalMeanRating);

internal sealed record CachedPoiEntry(
    long Id,
    string Name,
    string NormalizedName,
    int CategoryId,
    string CategoryName,
    string NormalizedCategory,
    string? Address,
    string NormalizedAddress,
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
    string[] Tags);

internal static class PoiCatalogCache
{
    private const string ReviewStatsKey = "ExplorePois.ReviewStats.v1";
    private const string ActiveCatalogKey = "ExplorePois.ActiveCatalog.v1";

    internal static async Task<PoiReviewSnapshot> GetReviewStatsAsync(
        IApplicationDbContext dbContext,
        IMemoryCache? cache,
        CancellationToken cancellationToken)
    {
        if (cache is not null && cache.TryGetValue<PoiReviewSnapshot>(ReviewStatsKey, out var cached) && cached is not null)
        {
            return cached;
        }

        var rows = await TripReviewAggregateReader.QueryPoiReviews(dbContext)
            .GroupBy(r => r.TargetId)
            .Select(g => new
            {
                TargetId = g.Key,
                Sum = g.Sum(r => (decimal)r.Rating),
                Count = g.Count(),
            })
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
        var snapshot = new PoiReviewSnapshot(byPoi, globalMean);

        cache?.Set(ReviewStatsKey, snapshot, TimeSpan.FromSeconds(60));
        return snapshot;
    }

    internal static async Task<IReadOnlyList<CachedPoiEntry>> GetActiveCatalogAsync(
        IApplicationDbContext dbContext,
        IMemoryCache? cache,
        CancellationToken cancellationToken)
    {
        if (cache is not null && cache.TryGetValue<IReadOnlyList<CachedPoiEntry>>(ActiveCatalogKey, out var cached) && cached is not null)
        {
            return cached;
        }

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

        var tagsByPoi = tagRows
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.Select(x => x.TagName).ToArray());

        var entries = new List<CachedPoiEntry>(pois.Count);
        foreach (var p in pois)
        {
            entries.Add(new CachedPoiEntry(
                p.Id,
                p.Name,
                NormalizeSearch(p.Name),
                p.CategoryId,
                p.CategoryName,
                NormalizeSearch(p.CategoryName),
                p.Address,
                NormalizeSearch(p.Address),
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
                tagsByPoi.GetValueOrDefault(p.Id) ?? []));
        }

        cache?.Set(ActiveCatalogKey, (IReadOnlyList<CachedPoiEntry>)entries, TimeSpan.FromMinutes(3));
        return entries;
    }

    internal static string NormalizeSearch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var normalized = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            sb.Append(ch switch
            {
                'đ' or 'Đ' => 'd',
                _ => char.ToLowerInvariant(ch),
            });
        }

        return sb.ToString();
    }
}
