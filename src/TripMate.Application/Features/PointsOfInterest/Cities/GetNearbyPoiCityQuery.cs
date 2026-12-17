using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.PointsOfInterest.Cities;

public sealed record GetNearbyPoiCityQuery(decimal Latitude, decimal Longitude) : IRequest<Result<PoiCityDto?>>
{
    public const double MaxDistanceKm = 40;
}
