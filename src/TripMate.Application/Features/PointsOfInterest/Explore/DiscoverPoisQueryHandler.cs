using MediatR;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Scheduling.Personalization;

namespace TripMate.Application.Features.PointsOfInterest.Explore;

internal sealed record DiscoveryContext(long TravelerId, string Feed, string? Style, DiscoveryRanker Ranker);

public sealed class DiscoverPoisQueryHandler(
    IApplicationDbContext db,
    IDateTimeProvider clock,
    ILogger<ExplorePoisQueryHandler> logger,
    IMemoryCache cache,
    PersonalBehaviorFeatureAggregator behavior,
    IOptions<PersonalizationRankingOptions> options)
    : IRequestHandler<DiscoverPoisQuery, Result<PagedPoiResponseDto>>
{
    public Task<Result<PagedPoiResponseDto>> Handle(DiscoverPoisQuery request, CancellationToken cancellationToken)
    {
        var explore = new ExplorePoisQueryHandler(db, clock, logger, cache);
        var context = new DiscoveryContext(request.TravelerId, request.Feed, request.Style,
            new DiscoveryRanker(db, behavior, options.Value, cache, clock, logger));
        var filters = request.Feed == DiscoverPoisQuery.FeedPersonalized
            ? request.Filters with { Sort = ExplorePoisQuery.SortPopular }
            : request.Filters;
        return explore.HandleCore(filters, context, cancellationToken);
    }
}