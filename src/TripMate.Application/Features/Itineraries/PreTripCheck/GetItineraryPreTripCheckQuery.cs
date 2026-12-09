using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Itineraries.PreTripCheck;

public sealed record GetItineraryPreTripCheckQuery(long ItineraryId, long TravelerUserId)
    : IRequest<Result<ItineraryPreTripCheckDto>>;