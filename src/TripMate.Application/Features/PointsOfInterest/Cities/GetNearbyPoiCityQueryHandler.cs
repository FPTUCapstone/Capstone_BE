using MediatR;

using Microsoft.Extensions.Caching.Memory;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Explore;

namespace TripMate.Application.Features.PointsOfInterest.Cities;

public sealed class GetNearbyPoiCityQueryHandler(
    ISender sender,
    IApplicationDbContext? dbContext = null,
    IMemoryCache? cache = null)
    : IRequestHandler<GetNearbyPoiCityQuery, Result<PoiCityDto?>>
{
    private const double NearestPoiMaxDistanceKm = 15.0;

    public async Task<Result<PoiCityDto?>> Handle(GetNearbyPoiCityQuery query, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetPoiCitiesQuery(), cancellationToken);
        if (!result.IsSuccess)
        {
            return Result.Failure<PoiCityDto?>(result.ErrorCode!, result.ErrorMessage!, result.ErrorMetadata);
        }

        if (result.Value.Count == 0)
        {
            return Result.Success<PoiCityDto?>(null);
        }

        var citiesByName = result.Value.ToDictionary(c => c.City, StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<CachedPoiEntry>? catalog = null;
        if (PoiCatalogCache.TryGetCachedActiveCatalog(cache, out var cachedCatalog))
        {
            catalog = cachedCatalog;
        }
        else if (dbContext is not null)
        {
            catalog = await PoiCatalogCache.GetActiveCatalogAsync(dbContext, cache, cancellationToken);
        }

        if (catalog is not null)
        {
            var nearestPoi = catalog
                .Where(poi => poi.City is not null && citiesByName.ContainsKey(poi.City))
                .Select(poi => new
                {
                    City = poi.City!,
                    Distance = DistanceKm(query.Latitude, query.Longitude, poi.Latitude, poi.Longitude),
                })
                .Where(x => x.Distance <= NearestPoiMaxDistanceKm)
                .OrderBy(x => x.Distance)
                .ThenBy(x => x.City, StringComparer.Ordinal)
                .FirstOrDefault();

            if (nearestPoi is not null)
            {
                return Result.Success<PoiCityDto?>(citiesByName[nearestPoi.City]);
            }
        }

        var city = result.Value
            .Select(city => new { City = city, Distance = DistanceKm(query.Latitude, query.Longitude, city.CenterLatitude, city.CenterLongitude) })
            .Where(x => x.Distance <= GetNearbyPoiCityQuery.MaxDistanceKm)
            .OrderBy(x => x.Distance)
            .ThenBy(x => x.City.City, StringComparer.Ordinal)
            .Select(x => x.City)
            .FirstOrDefault();
        return Result.Success<PoiCityDto?>(city);
    }

    private static double DistanceKm(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
    {
        const double radians = Math.PI / 180;
        var radLat1 = (double)lat1 * radians;
        var radLat2 = (double)lat2 * radians;
        var dLat = radLat2 - radLat1;
        var dLon = ((double)lon2 - (double)lon1) * radians;
        var a = Math.Pow(Math.Sin(dLat / 2), 2)
            + Math.Cos(radLat1) * Math.Cos(radLat2) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 6371.0088 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}