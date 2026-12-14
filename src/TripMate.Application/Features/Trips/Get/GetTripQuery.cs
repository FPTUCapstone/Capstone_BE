using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Trips.Common;

namespace TripMate.Application.Features.Trips.Get;

public sealed record GetTripQuery(long TripId, long TravelerUserId) : IRequest<Result<TripResponse>>;