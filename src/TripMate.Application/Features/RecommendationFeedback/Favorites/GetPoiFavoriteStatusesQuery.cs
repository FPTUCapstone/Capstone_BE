using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.RecommendationFeedback.Favorites;

public sealed record GetPoiFavoriteStatusesQuery(long TravelerUserId, long[] Ids) : IRequest<Result<long[]>>
{
    public const int MaxIds = 100;
}
