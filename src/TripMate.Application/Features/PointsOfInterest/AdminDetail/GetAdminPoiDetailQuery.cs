using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.PointsOfInterest.AdminDetail;

public sealed record GetAdminPoiDetailQuery(long Id) : IRequest<Result<AdminPoiDetailDto>>;