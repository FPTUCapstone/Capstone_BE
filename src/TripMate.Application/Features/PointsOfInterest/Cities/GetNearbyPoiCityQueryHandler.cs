using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.PointsOfInterest.Cities;

public sealed class GetNearbyPoiCityQueryHandler(ISender sender)
    : IRequestHandler<GetNearbyPoiCityQuery, Result<PoiCityDto?>>
{
    public async Task<Result<PoiCityDto?>> Handle(GetNearbyPoiCityQuery query, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetPoiCitiesQuery(), cancellationToken);
        if (!result.IsSuccess)
        {
            return Result.Failure<PoiCityDto?>(result.ErrorCode!, result.ErrorMessage!, result.ErrorMetadata);
        }

        var city = result.Value
            .Select(city => new { City = city, Distance = DistanceKm(query, city) })
            .Where(x => x.Distance <= GetNearbyPoiCityQuery.MaxDistanceKm)
            .OrderBy(x => x.Distance)
            .ThenBy(x => x.City.City, StringComparer.Ordinal)
            .Select(x => x.City)
            .FirstOrDefault();
        return Result.Success<PoiCityDto?>(city);
    }

    private static double DistanceKm(GetNearbyPoiCityQuery query, PoiCityDto city)
    {
        const double radians = Math.PI / 180;
        var lat = (double)query.Latitude * radians;
        var cityLat = (double)city.CenterLatitude * radians;
        var dLat = cityLat - lat;
        var dLon = ((double)city.CenterLongitude - (double)query.Longitude) * radians;
        var a = Math.Pow(Math.Sin(dLat / 2), 2)
            + Math.Cos(lat) * Math.Cos(cityLat) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 6371.0088 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}
