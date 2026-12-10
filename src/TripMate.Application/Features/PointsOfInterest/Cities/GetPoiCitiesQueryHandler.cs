using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Cities;

public sealed class GetPoiCitiesQueryHandler(IApplicationDbContext dbContext)
    : IRequestHandler<GetPoiCitiesQuery, Result<IReadOnlyList<PoiCityDto>>>
{
    public async Task<Result<IReadOnlyList<PoiCityDto>>> Handle(
        GetPoiCitiesQuery request,
        CancellationToken cancellationToken)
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

        IReadOnlyList<PoiCityDto> cities = rows
            .OrderByDescending(row => row.PoiCount)
            .ThenBy(row => row.City, StringComparer.Create(
                new System.Globalization.CultureInfo("vi-VN"), ignoreCase: true))
            .Select(row => new PoiCityDto(
                row.City,
                row.PoiCount,
                Math.Round(row.Latitude, 6, MidpointRounding.AwayFromZero),
                Math.Round(row.Longitude, 6, MidpointRounding.AwayFromZero)))
            .ToList();

        return Result.Success(cities);
    }
}
