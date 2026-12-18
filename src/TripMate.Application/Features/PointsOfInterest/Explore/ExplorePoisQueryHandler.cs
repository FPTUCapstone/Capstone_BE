using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.TripReviews.Common;
using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Explore;

public sealed class ExplorePoisQueryHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider dateTimeProvider,
    ILogger<ExplorePoisQueryHandler> logger,
    IMemoryCache? cache = null)
    : IRequestHandler<ExplorePoisQuery, Result<PagedPoiResponseDto>>
{
    private const double EarthRadiusKm = 6371.0088;
    private const double DegreesToRadians = Math.PI / 180.0;

    public Task<Result<PagedPoiResponseDto>> Handle(
        ExplorePoisQuery request,
        CancellationToken cancellationToken) => HandleCore(request, null, cancellationToken);

    internal async Task<Result<PagedPoiResponseDto>> HandleCore(
        ExplorePoisQuery request,
        DiscoveryContext? discovery,
        CancellationToken cancellationToken)
    {
        var page = request.Page > 0 ? request.Page : ExplorePoisQuery.DefaultPage;
        var pageSize = request.PageSize > 0 ? request.PageSize : ExplorePoisQuery.DefaultPageSize;
        var (vietnamDay, vietnamTime) = PoiOpeningState.GetVietnamDayAndTime(dateTimeProvider.UtcNow);

        decimal? originLat = request.OriginLatitude.HasValue
            ? Math.Round(request.OriginLatitude.Value, 6, MidpointRounding.AwayFromZero)
            : null;
        decimal? originLon = request.OriginLongitude.HasValue
            ? Math.Round(request.OriginLongitude.Value, 6, MidpointRounding.AwayFromZero)
            : null;
        var hasOrigin = originLat.HasValue && originLon.HasValue;

        var isPublicCacheable = cache is not null
            && discovery is null
            && !hasOrigin
            && string.IsNullOrWhiteSpace(request.Search);
        var publicCacheKey = (
            "ExplorePois.PublicPage.v1",
            request.City?.Trim(),
            request.CategoryId,
            request.CategorySearch,
            request.OpenNow,
            request.Sort,
            page,
            pageSize,
            vietnamDay,
            request.OpenNow ? (vietnamTime.Hour * 60 + vietnamTime.Minute) : 0);

        if (isPublicCacheable && cache!.TryGetValue<PagedPoiResponseDto>(publicCacheKey, out var cachedPage) && cachedPage is not null)
        {
            return Result.Success(cachedPage);
        }

        // Phase 1: Filter, rank, and slice using cached lightweight catalog & 1-query review aggregates.
        var catalog = await PoiCatalogCache.GetActiveCatalogAsync(dbContext, cache, cancellationToken);
        var reviews = await PoiCatalogCache.GetReviewStatsAsync(dbContext, cache, cancellationToken);

        IEnumerable<CachedPoiEntry> filtered = catalog;

        if (request.CategoryId.HasValue)
        {
            var categoryId = request.CategoryId.Value;
            filtered = filtered.Where(p => p.CategoryId == categoryId);
        }

        if (!string.IsNullOrWhiteSpace(request.City))
        {
            var city = request.City.Trim();
            filtered = filtered.Where(p => string.Equals(p.City, city, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = PoiCatalogCache.NormalizeSearch(request.Search.Trim());
            filtered = filtered.Where(p =>
                p.NormalizedName.Contains(term, StringComparison.Ordinal)
                || p.NormalizedAddress.Contains(term, StringComparison.Ordinal)
                || p.NormalizedCategory.Contains(term, StringComparison.Ordinal));
        }

        if (!string.IsNullOrWhiteSpace(request.AddressSearch))
        {
            var addressTerm = PoiCatalogCache.NormalizeSearch(request.AddressSearch.Trim());
            filtered = filtered.Where(p => p.NormalizedAddress.Contains(addressTerm, StringComparison.Ordinal));
        }

        if (!string.IsNullOrWhiteSpace(request.CategorySearch))
        {
            var categoryTerm = PoiCatalogCache.NormalizeSearch(request.CategorySearch.Trim());
            filtered = filtered.Where(p => p.NormalizedCategory.Contains(categoryTerm, StringComparison.Ordinal));
        }

        if (request.InterestTagNames?.Count > 0)
        {
            var normalizedInterests = request.InterestTagNames
                .Select(TravelerPreferenceScoring.NormalizePoiPreferenceToken)
                .ToHashSet(StringComparer.Ordinal);
            filtered = filtered.Where(p => p.Tags.Any(t =>
                normalizedInterests.Contains(TravelerPreferenceScoring.NormalizePoiPreferenceToken(t))));
        }

        if (discovery?.Feed == DiscoverPoisQuery.FeedFavorites)
        {
            var userId = discovery.TravelerId;
            var favoriteIds = await dbContext.PoiFavorites
                .AsNoTracking()
                .Where(f => f.TravelerUserId == userId)
                .Select(f => f.PointOfInterestId)
                .ToListAsync(cancellationToken);
            var favoriteSet = favoriteIds.ToHashSet();
            filtered = filtered.Where(p => favoriteSet.Contains(p.Id));
        }

        if (request.OpenNow)
        {
            var openIds = await dbContext.PointsOfInterest
                .AsNoTracking()
                .Where(p => p.Status == PointOfInterestStatus.Active
                    && p.OpeningHours.Any(h =>
                        h.DayOfWeek == vietnamDay
                        && !h.IsClosed
                        && h.OpenTime <= vietnamTime
                        && vietnamTime < h.CloseTime))
                .Select(p => p.Id)
                .ToListAsync(cancellationToken);
            var openSet = openIds.ToHashSet();
            filtered = filtered.Where(p => openSet.Contains(p.Id));
        }

        var lat1Rad = hasOrigin ? (double)originLat!.Value * DegreesToRadians : 0.0;
        var lon1Rad = hasOrigin ? (double)originLon!.Value * DegreesToRadians : 0.0;
        var maxDistance = hasOrigin && request.MaxDistanceKm.HasValue ? (double?)request.MaxDistanceKm.Value : null;

        var candidatesWithDistance = new List<(CachedPoiEntry Poi, double? Distance)>();
        foreach (var poi in filtered)
        {
            double? distance = null;
            if (hasOrigin)
            {
                var dLat = ((double)poi.Latitude * DegreesToRadians - lat1Rad) / 2.0;
                var dLon = ((double)poi.Longitude * DegreesToRadians - lon1Rad) / 2.0;
                var a = Math.Sin(dLat) * Math.Sin(dLat)
                    + Math.Cos(lat1Rad) * Math.Cos((double)poi.Latitude * DegreesToRadians)
                    * Math.Sin(dLon) * Math.Sin(dLon);
                distance = EarthRadiusKm * 2.0 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0.0, 1.0)));

                if (maxDistance.HasValue && distance.Value > maxDistance.Value)
                {
                    continue;
                }
            }

            candidatesWithDistance.Add((poi, distance));
        }

        var promotion = discovery is { Feed: DiscoverPoisQuery.FeedPersonalized }
            ? await discovery.Ranker.RankFromCandidatesAsync(
                candidatesWithDistance.Select(c => c.Poi).ToArray(),
                discovery.TravelerId,
                discovery.Style,
                request,
                cancellationToken)
            : DiscoveryPromotion.Empty;

        var totalCount = candidatesWithDistance.Count;
        if (totalCount == 0)
        {
            var emptyDto = new PagedPoiResponseDto(
                page, pageSize, 0, 0, [],
                promotion.HasPreferences, promotion.Matches.Count);
            if (isPublicCacheable)
            {
                cache!.Set(publicCacheKey, emptyDto, TimeSpan.FromSeconds(request.OpenNow ? 15 : 30));
            }
            return Result.Success(emptyDto);
        }

        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
        if (page > totalPages)
        {
            var outOfRangeDto = new PagedPoiResponseDto(
                page, pageSize, totalCount, totalPages, [],
                promotion.HasPreferences, promotion.Matches.Count);
            if (isPublicCacheable)
            {
                cache!.Set(publicCacheKey, outOfRangeDto, TimeSpan.FromSeconds(request.OpenNow ? 15 : 30));
            }
            return Result.Success(outOfRangeDto);
        }

        const double priorCount = ExplorePoisQuery.WeightedRatingPriorCount;
        var globalMeanRating = reviews.GlobalMeanRating;

        var enriched = candidatesWithDistance.Select(c =>
        {
            var hasStat = reviews.ByPoi.TryGetValue(c.Poi.Id, out var stat);
            var reviewCount = hasStat ? stat!.Count : 0;
            var averageRating = hasStat ? (decimal?)stat!.Average : null;
            var weighted = reviewCount > 0
                ? ((double)reviewCount / (reviewCount + priorCount)) * (double)averageRating!.Value
                    + (priorCount / (reviewCount + priorCount)) * globalMeanRating
                : 0.0;
            return (c.Poi, c.Distance, AverageRating: averageRating, ReviewCount: reviewCount, Weighted: weighted);
        });

        IEnumerable<(CachedPoiEntry Poi, double? Distance, decimal? AverageRating, int ReviewCount, double Weighted)> sorted =
            promotion.Matches.Count > 0
                ? enriched
                    .OrderByDescending(x => promotion.Matches.ContainsKey(x.Poi.Id))
                    .ThenByDescending(x => promotion.Matches.TryGetValue(x.Poi.Id, out var m) && m.StyleMatch)
                    .ThenByDescending(x => promotion.Matches.TryGetValue(x.Poi.Id, out var m) ? m.Score : 0m)
                    .ThenByDescending(x => x.ReviewCount > 0)
                    .ThenByDescending(x => x.Weighted)
                    .ThenByDescending(x => x.ReviewCount)
                    .ThenBy(x => x.Poi.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => x.Poi.Id)
                : request.Sort switch
                {
                    ExplorePoisQuery.SortDistance => enriched
                        .OrderBy(x => x.Distance)
                        .ThenBy(x => x.Poi.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.Poi.Id),
                    ExplorePoisQuery.SortRating => enriched
                        .OrderByDescending(x => x.AverageRating.HasValue)
                        .ThenByDescending(x => x.AverageRating)
                        .ThenByDescending(x => x.ReviewCount)
                        .ThenBy(x => x.Poi.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.Poi.Id),
                    ExplorePoisQuery.SortPopular => enriched
                        .OrderByDescending(x => x.ReviewCount > 0)
                        .ThenByDescending(x => x.Weighted)
                        .ThenByDescending(x => x.ReviewCount)
                        .ThenBy(x => x.Poi.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.Poi.Id),
                    _ => enriched
                        .OrderBy(x => x.Poi.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.Poi.Id),
                };

        var offset = checked((page - 1) * pageSize);
        var pageSlice = sorted.Skip(offset).Take(pageSize).ToArray();
        var pageIds = pageSlice.Select(x => x.Poi.Id).ToArray();

        // Phase 2: Hydrate photos, opening hours, and legacy conflict ONLY for the 20 page IDs.
        var photoRows = await dbContext.PoiPhotos
            .AsNoTracking()
            .Where(ph => pageIds.Contains(ph.PointOfInterestId))
            .Select(ph => new { ph.PointOfInterestId, ph.SortOrder, ph.Id, ph.Url })
            .ToListAsync(cancellationToken);

        var thumbnailByPoi = photoRows
            .GroupBy(ph => ph.PointOfInterestId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(ph => ph.SortOrder).ThenBy(ph => ph.Id).Select(ph => ph.Url).FirstOrDefault());

        var hoursRows = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(p => pageIds.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                HasHours = p.OpeningHours.Any(),
                Today = p.OpeningHours
                    .Where(h => h.DayOfWeek == vietnamDay)
                    .Select(h => new { h.IsClosed, h.OpenTime, h.CloseTime })
                    .FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        var hoursByPoi = hoursRows.ToDictionary(x => x.Id);

        var hasLegacyConflict = await TripReviewAggregateReader
            .QueryConflictingLegacyPoiTargetIds(dbContext)
            .Where(targetId => pageIds.Contains(targetId))
            .AnyAsync(cancellationToken);

        if (hasLegacyConflict)
        {
            logger.LogWarning(
                "TM-79 aggregate integrity overlap: canonical reviews won over legacy POI reviews in the Explore result page.");
        }

        var items = pageSlice.Select(x =>
        {
            hoursByPoi.TryGetValue(x.Poi.Id, out var hourInfo);
            var today = hourInfo?.Today;
            var isOpenNow = today is not null
                && !today.IsClosed
                && today.OpenTime <= vietnamTime
                && vietnamTime < today.CloseTime;

            return new PoiListItemDto(
                x.Poi.Id,
                x.Poi.Name,
                x.Poi.CategoryId,
                x.Poi.CategoryName,
                x.Poi.Latitude,
                x.Poi.Longitude,
                x.Poi.Address,
                x.Poi.IndoorOutdoor,
                x.Poi.AverageVisitDurationMinutes,
                x.Poi.HasShelter,
                TripReviewAggregateDto.Round(x.AverageRating),
                x.ReviewCount,
                thumbnailByPoi.GetValueOrDefault(x.Poi.Id),
                x.Distance.HasValue
                    ? Math.Round((decimal)x.Distance.Value, 2, MidpointRounding.AwayFromZero)
                    : null,
                isOpenNow,
                x.Poi.City,
                today is null
                    ? null
                    : new PoiOpeningHourDto(vietnamDay, today.OpenTime, today.CloseTime, today.IsClosed),
                promotion.Matches.TryGetValue(x.Poi.Id, out var match) ? match.Reason : null,
                !string.IsNullOrWhiteSpace(x.Poi.City) && x.ReviewCount >= 10 && x.AverageRating >= 4.5m,
                x.Poi.EstimatedVisitCost,
                CostKindPolicy.FromCategory(x.Poi.CategoryName),
                hourInfo?.HasHours == true ? "scheduled" : "unknown",
                x.Poi.VerifiedAtUtc.HasValue);
        }).ToList();

        var response = new PagedPoiResponseDto(
            page,
            pageSize,
            totalCount,
            totalPages,
            items,
            promotion.HasPreferences,
            promotion.Matches.Count);

        if (isPublicCacheable)
        {
            cache!.Set(publicCacheKey, response, TimeSpan.FromSeconds(request.OpenNow ? 15 : 30));
        }

        return Result.Success(response);
    }
}