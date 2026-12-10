using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.TripReviews.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Explore;

public sealed class ExplorePoisQueryHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider dateTimeProvider,
    ILogger<ExplorePoisQueryHandler> logger)
    : IRequestHandler<ExplorePoisQuery, Result<PagedPoiResponseDto>>
{
    private const double EarthRadiusKm = 6371.0088;
    private const double DegreesToRadians = Math.PI / 180.0;

    public async Task<Result<PagedPoiResponseDto>> Handle(
        ExplorePoisQuery request,
        CancellationToken cancellationToken)
    {
        var query = dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(p => p.Status == PointOfInterestStatus.Active);

        if (request.CategoryId.HasValue)
        {
            query = query.Where(p => p.CategoryId == request.CategoryId.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var searchPattern = $"%{EscapeLikePattern(request.Search.Trim())}%";
            query = query.Where(p => EF.Functions.Like(p.Name, searchPattern, @"\"));
        }

        if (!string.IsNullOrWhiteSpace(request.City))
        {
            var city = request.City.Trim();
            query = query.Where(p => p.City == city);
        }

        var (vietnamDay, vietnamTime) = PoiOpeningState.GetVietnamDayAndTime(dateTimeProvider.UtcNow);

        var globalMeanRating = 0.0;
        if (request.Sort == ExplorePoisQuery.SortPopular)
        {
            var mean = await TripReviewAggregateReader.QueryPoiReviews(dbContext)
                .AverageAsync(r => (decimal?)r.Rating, cancellationToken);
            globalMeanRating = (double)(mean ?? 0m);
        }

        const double priorCount = ExplorePoisQuery.WeightedRatingPriorCount;

        if (request.OpenNow)
        {
            query = query.Where(p => p.OpeningHours.Any(h =>
                h.DayOfWeek == vietnamDay
                && !h.IsClosed
                && h.OpenTime <= vietnamTime
                && vietnamTime < h.CloseTime));
        }

        decimal? originLat = request.OriginLatitude.HasValue
            ? Math.Round(request.OriginLatitude.Value, 6, MidpointRounding.AwayFromZero)
            : null;

        decimal? originLon = request.OriginLongitude.HasValue
            ? Math.Round(request.OriginLongitude.Value, 6, MidpointRounding.AwayFromZero)
            : null;

        var hasOrigin = originLat.HasValue && originLon.HasValue;
        var lat1Rad = hasOrigin ? (double)originLat!.Value * DegreesToRadians : 0.0;
        var lon1Rad = hasOrigin ? (double)originLon!.Value * DegreesToRadians : 0.0;

        var withHaversine = query.Select(p => new
        {
            Poi = p,
            HaversineA = hasOrigin
                ? (double?)(
                    Math.Sin(((double)p.Latitude * DegreesToRadians - lat1Rad) / 2.0)
                    * Math.Sin(((double)p.Latitude * DegreesToRadians - lat1Rad) / 2.0)
                    + Math.Cos(lat1Rad) * Math.Cos((double)p.Latitude * DegreesToRadians)
                    * Math.Sin(((double)p.Longitude * DegreesToRadians - lon1Rad) / 2.0)
                    * Math.Sin(((double)p.Longitude * DegreesToRadians - lon1Rad) / 2.0))
                : null,
        });

        var projected = withHaversine.Select(x => new
        {
            Poi = x.Poi,
            Distance = x.HaversineA.HasValue
                ? (double?)(EarthRadiusKm * 2.0 * Math.Asin(Math.Sqrt(
                    x.HaversineA.Value > 1.0
                        ? 1.0
                        : (x.HaversineA.Value < 0.0 ? 0.0 : x.HaversineA.Value))))
                : null,
            AverageRating = TripReviewAggregateReader.QueryPoiReviews(dbContext)
                .Where(r => r.TargetId == x.Poi.Id)
                .Average(r => (decimal?)r.Rating),
            ReviewCount = TripReviewAggregateReader.QueryPoiReviews(dbContext)
                .Count(r => r.TargetId == x.Poi.Id),
            HasLegacyConflict = TripReviewAggregateReader
                .QueryConflictingLegacyPoiTargetIds(dbContext)
                .Any(targetId => targetId == x.Poi.Id),
            ThumbnailUrl = dbContext.PoiPhotos
                .Where(ph => ph.PointOfInterestId == x.Poi.Id)
                .OrderBy(ph => ph.SortOrder)
                .ThenBy(ph => ph.Id)
                .Select(ph => ph.Url)
                .FirstOrDefault(),
            IsOpenNow = x.Poi.OpeningHours.Any(h =>
                h.DayOfWeek == vietnamDay
                && !h.IsClosed
                && h.OpenTime <= vietnamTime
                && vietnamTime < h.CloseTime),
            TodayIsClosed = x.Poi.OpeningHours
                .Where(h => h.DayOfWeek == vietnamDay)
                .Select(h => (bool?)h.IsClosed)
                .FirstOrDefault(),
            TodayOpenTime = x.Poi.OpeningHours
                .Where(h => h.DayOfWeek == vietnamDay)
                .Select(h => h.OpenTime)
                .FirstOrDefault(),
            TodayCloseTime = x.Poi.OpeningHours
                .Where(h => h.DayOfWeek == vietnamDay)
                .Select(h => h.CloseTime)
                .FirstOrDefault(),
        });

        if (hasOrigin && request.MaxDistanceKm.HasValue)
        {
            var maxDistance = (double)request.MaxDistanceKm.Value;
            projected = projected.Where(x => x.Distance <= maxDistance);
        }

        var totalCount = await projected.CountAsync(cancellationToken);

        var page = request.Page > 0 ? request.Page : ExplorePoisQuery.DefaultPage;
        var pageSize = request.PageSize > 0 ? request.PageSize : ExplorePoisQuery.DefaultPageSize;

        if (totalCount == 0)
        {
            return Result.Success(new PagedPoiResponseDto(
                page,
                pageSize,
                0,
                0,
                []));
        }

        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

        if (page > totalPages)
        {
            return Result.Success(new PagedPoiResponseDto(
                page,
                pageSize,
                totalCount,
                totalPages,
                []));
        }

        var offset = checked((page - 1) * pageSize);

        var sorted = request.Sort switch
        {
            ExplorePoisQuery.SortDistance => projected
                .OrderBy(x => x.Distance)
                .ThenBy(x => x.Poi.Name)
                .ThenBy(x => x.Poi.Id),
            ExplorePoisQuery.SortRating => projected
                .OrderByDescending(x => x.AverageRating.HasValue)
                .ThenByDescending(x => x.AverageRating)
                .ThenByDescending(x => x.ReviewCount)
                .ThenBy(x => x.Poi.Name)
                .ThenBy(x => x.Poi.Id),
            ExplorePoisQuery.SortPopular => projected
                .OrderByDescending(x => x.ReviewCount > 0)
                .ThenByDescending(x =>
                    ((double)x.ReviewCount / (x.ReviewCount + priorCount)) * (double)(x.AverageRating ?? 0m)
                    + (priorCount / (x.ReviewCount + priorCount)) * globalMeanRating)
                .ThenByDescending(x => x.ReviewCount)
                .ThenBy(x => x.Poi.Name)
                .ThenBy(x => x.Poi.Id),
            _ => projected
                .OrderBy(x => x.Poi.Name)
                .ThenBy(x => x.Poi.Id),
        };

        var pageRecords = await sorted
            .Skip(offset)
            .Take(pageSize)
            .Select(x => new
            {
                x.Poi.Id,
                x.Poi.Name,
                x.Poi.CategoryId,
                CategoryName = x.Poi.Category.Name,
                x.Poi.Latitude,
                x.Poi.Longitude,
                x.Poi.Address,
                x.Poi.IndoorOutdoor,
                x.Poi.AverageVisitDurationMinutes,
                x.Poi.HasShelter,
                x.AverageRating,
                x.ReviewCount,
                x.HasLegacyConflict,
                x.ThumbnailUrl,
                x.Distance,
                x.IsOpenNow,
                x.Poi.City,
                x.TodayIsClosed,
                x.TodayOpenTime,
                x.TodayCloseTime,
            })
            .ToListAsync(cancellationToken);

        if (pageRecords.Any(item => item.HasLegacyConflict))
        {
            logger.LogWarning(
            "TM-79 aggregate integrity overlap: canonical reviews won over legacy POI reviews in the Explore result page.");
        }

        var items = pageRecords.Select(x => new PoiListItemDto(
            x.Id,
            x.Name,
            x.CategoryId,
            x.CategoryName,
            x.Latitude,
            x.Longitude,
            x.Address,
            x.IndoorOutdoor,
            x.AverageVisitDurationMinutes,
            x.HasShelter,
            TripReviewAggregateDto.Round(x.AverageRating),
            x.ReviewCount,
            x.ThumbnailUrl,
            x.Distance.HasValue
                ? Math.Round((decimal)x.Distance.Value, 2, MidpointRounding.AwayFromZero)
                : null,
            x.IsOpenNow,
            x.City,
            x.TodayIsClosed is null
                ? null
                : new PoiOpeningHourDto(vietnamDay, x.TodayOpenTime, x.TodayCloseTime, x.TodayIsClosed.Value)))
            .ToList();

        return Result.Success(new PagedPoiResponseDto(
            page,
            pageSize,
            totalCount,
            totalPages,
            items));
    }

    private static string EscapeLikePattern(string input) =>
        input
            .Replace(@"\", @"\\")
            .Replace("%", @"\%")
            .Replace("_", @"\_")
            .Replace("[", @"\[")
            .Replace("]", @"\]");
}