using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.PointsOfInterest.Cities;

public sealed record GetPoiCitiesQuery : IRequest<Result<IReadOnlyList<PoiCityDto>>>;
