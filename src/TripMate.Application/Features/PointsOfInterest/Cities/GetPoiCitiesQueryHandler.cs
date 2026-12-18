using System.Globalization;

using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Cities;

public sealed class GetPoiCitiesQueryHandler(
    IApplicationDbContext dbContext,
    IMemoryCache? cache = null)
    : IRequestHandler<GetPoiCitiesQuery, Result<IReadOnlyList<PoiCityDto>>>
{
    private static readonly StringComparer VietnameseComparer =
        StringComparer.Create(new CultureInfo("vi-VN"), ignoreCase: true);

    public async Task<Result<IReadOnlyList<PoiCityDto>>> Handle(
        GetPoiCitiesQuery request,
        CancellationToken cancellationToken)
    {
        if (cache is not null
            && cache.TryGetValue<IReadOnlyList<PoiCityDto>>(PoiCatalogCache.CitiesKey, out var cached)
            && cached is not null)
        {
            return Result.Success(cached);
        }

        if (PoiCatalogCache.TryGetCachedActiveCatalog(cache, out var catalog))
        {
            IReadOnlyList<PoiCityDto> derived = catalog
                .Where(poi => poi.City is not null)
                .GroupBy(poi => poi.City!)
                .Select(group => new
                {
                    City = group.Key,
                    PoiCount = group.Count(),
                    Latitude = group.Average(poi => poi.Latitude),
                    Longitude = group.Average(poi => poi.Longitude),
                })
                .OrderByDescending(row => row.PoiCount)
                .ThenBy(row => row.City, VietnameseComparer)
                .Select(row => new PoiCityDto(
                    row.City,
                    row.PoiCount,
                    Math.Round(row.Latitude, 6, MidpointRounding.AwayFromZero),
                    Math.Round(row.Longitude, 6, MidpointRounding.AwayFromZero)))
                .ToList();

            cache!.Set(PoiCatalogCache.CitiesKey, derived, TimeSpan.FromMinutes(3));
            return Result.Success(derived);
        }

        if (cache is null)
        {
            return Result.Success(await LoadCitiesAsync(cancellationToken));
        }

        await PoiCatalogCache.CitiesLock.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue<IReadOnlyList<PoiCityDto>>(PoiCatalogCache.CitiesKey, out cached)
                && cached is not null)
            {
                return Result.Success(cached);
            }

            var cities = await LoadCitiesAsync(cancellationToken);
            cache.Set(PoiCatalogCache.CitiesKey, cities, TimeSpan.FromMinutes(3));
            return Result.Success(cities);
        }
        finally
        {
            PoiCatalogCache.CitiesLock.Release();
        }
    }

    private async Task<IReadOnlyList<PoiCityDto>> LoadCitiesAsync(CancellationToken cancellationToken)
    {
        var rows = await dbContext.PointsOfInterest
            .AsNoTracking()
            .Where(poi => poi.Status == PointOfInterestStatus.Active && poi.City != null)
            .GroupBy(poi => poi.City!)
            .Select(group => new
            {
                City = group.Key,
                PoiCount = group.Count(),
                Latitude = group.Average(poi => poi.Latitude),
                Longitude = group.Average(poi => poi.Longitude),
            })
            .ToListAsync(cancellationToken);

        return rows
            .OrderByDescending(row => row.PoiCount)
            .ThenBy(row => row.City, VietnameseComparer)
            .Select(row => new PoiCityDto(
                row.City,
                row.PoiCount,
                Math.Round(row.Latitude, 6, MidpointRounding.AwayFromZero),
                Math.Round(row.Longitude, 6, MidpointRounding.AwayFromZero)))
            .ToList();
    }
}