using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.RecommendationFeedback.Favorites;

public sealed class GetPoiFavoriteStatusesQueryHandler(IApplicationDbContext dbContext)
    : IRequestHandler<GetPoiFavoriteStatusesQuery, Result<long[]>>
{
    public async Task<Result<long[]>> Handle(GetPoiFavoriteStatusesQuery query, CancellationToken cancellationToken)
    {
        var ids = await dbContext.PoiFavorites.AsNoTracking()
            .Where(f => f.TravelerUserId == query.TravelerUserId && query.Ids.Contains(f.PointOfInterestId))
            .Select(f => f.PointOfInterestId)
            .ToArrayAsync(cancellationToken);
        return Result.Success(ids);
    }
}
