using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Personalization;

public sealed record PersonalBehaviorCounts(
    int LikeCount,
    int DislikeCount,
    int SkipCount);

public sealed record CategoryBehaviorCounts(
    int LikeCount,
    int DislikeCount,
    int SkipCount,
    int DistinctInteractedPoiCount);

public sealed record PersonalBehaviorAggregation(
    IReadOnlyDictionary<long, PersonalBehaviorCounts> PoiCounts,
    IReadOnlyDictionary<int, CategoryBehaviorCounts> CategoryCounts);

public sealed class PersonalBehaviorFeatureAggregator(
    IApplicationDbContext dbContext,
    IMemoryCache? cache = null)
{
    private readonly IApplicationDbContext _dbContext =
        dbContext ?? throw new ArgumentNullException(nameof(dbContext));

    private sealed record TravelerBehaviorRow(
        long PoiId,
        int CategoryId,
        int LikeCount,
        int DislikeCount,
        int SkipCount);

    public async Task<PersonalBehaviorAggregation> AggregateAsync(
        long travelerUserId,
        IReadOnlyCollection<long> candidatePoiIds,
        IReadOnlyCollection<int> relevantCategoryIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidatePoiIds);
        ArgumentNullException.ThrowIfNull(relevantCategoryIds);

        HashSet<long> candidatePoiIdSet = candidatePoiIds.ToHashSet();
        HashSet<int> relevantCategoryIdSet = relevantCategoryIds.ToHashSet();
        if (candidatePoiIdSet.Count == 0 && relevantCategoryIdSet.Count == 0)
        {
            return new PersonalBehaviorAggregation(
                new Dictionary<long, PersonalBehaviorCounts>(),
                new Dictionary<int, CategoryBehaviorCounts>());
        }

        if (cache is not null)
        {
            return await AggregateCachedAsync(
                travelerUserId,
                candidatePoiIdSet,
                relevantCategoryIdSet,
                cancellationToken);
        }

        var poiCounts = new Dictionary<long, PersonalBehaviorCounts>();
        var categoryCounts = new Dictionary<int, CategoryBehaviorCounts>();

        if (candidatePoiIdSet.Count > 0)
        {
            var poiRows = await _dbContext.RecommendationBehaviorEvents
                .AsNoTracking()
                .Where(behaviorEvent =>
                    behaviorEvent.TravelerUserId == travelerUserId
                    && (behaviorEvent.EventType == RecommendationEventType.Like
                        || behaviorEvent.EventType == RecommendationEventType.Dislike
                        || behaviorEvent.EventType == RecommendationEventType.Skip))
                .GroupBy(behaviorEvent => behaviorEvent.PointOfInterestId)
                .Select(group => new
                {
                    PoiId = group.Key,
                    LikeCount = group.Count(behaviorEvent =>
                        behaviorEvent.EventType == RecommendationEventType.Like),
                    DislikeCount = group.Count(behaviorEvent =>
                        behaviorEvent.EventType == RecommendationEventType.Dislike),
                    SkipCount = group.Count(behaviorEvent =>
                        behaviorEvent.EventType == RecommendationEventType.Skip),
                })
                .ToListAsync(cancellationToken);

            poiCounts = poiRows
                .Where(row => candidatePoiIdSet.Contains(row.PoiId))
                .ToDictionary(
                    row => row.PoiId,
                    row => new PersonalBehaviorCounts(
                        row.LikeCount,
                        row.DislikeCount,
                        row.SkipCount));
        }

        if (relevantCategoryIdSet.Count > 0)
        {
            var categoryRows = await (
                from behaviorEvent in _dbContext.RecommendationBehaviorEvents.AsNoTracking()
                join poi in _dbContext.PointsOfInterest.AsNoTracking()
                    on behaviorEvent.PointOfInterestId equals poi.Id
                where behaviorEvent.TravelerUserId == travelerUserId
                    && (behaviorEvent.EventType == RecommendationEventType.Like
                        || behaviorEvent.EventType == RecommendationEventType.Dislike
                        || behaviorEvent.EventType == RecommendationEventType.Skip)
                group behaviorEvent by poi.CategoryId into grouped
                select new
                {
                    CategoryId = grouped.Key,
                    LikeCount = grouped.Count(behaviorEvent =>
                        behaviorEvent.EventType == RecommendationEventType.Like),
                    DislikeCount = grouped.Count(behaviorEvent =>
                        behaviorEvent.EventType == RecommendationEventType.Dislike),
                    SkipCount = grouped.Count(behaviorEvent =>
                        behaviorEvent.EventType == RecommendationEventType.Skip),
                    DistinctInteractedPoiCount = grouped
                        .Select(behaviorEvent => behaviorEvent.PointOfInterestId)
                        .Distinct()
                        .Count(),
                }).ToListAsync(cancellationToken);

            categoryCounts = categoryRows
                .Where(row => relevantCategoryIdSet.Contains(row.CategoryId))
                .ToDictionary(
                    row => row.CategoryId,
                    row => new CategoryBehaviorCounts(
                        row.LikeCount,
                        row.DislikeCount,
                        row.SkipCount,
                        row.DistinctInteractedPoiCount));
        }

        return new PersonalBehaviorAggregation(poiCounts, categoryCounts);
    }

    private async Task<PersonalBehaviorAggregation> AggregateCachedAsync(
        long travelerUserId,
        HashSet<long> candidatePoiIdSet,
        HashSet<int> relevantCategoryIdSet,
        CancellationToken cancellationToken)
    {
        var key = ("PersonalBehavior.Traveler.v1", travelerUserId);
        if (!cache!.TryGetValue<IReadOnlyList<TravelerBehaviorRow>>(key, out var rows) || rows is null)
        {
            rows = await (
                from behaviorEvent in _dbContext.RecommendationBehaviorEvents.AsNoTracking()
                join poi in _dbContext.PointsOfInterest.AsNoTracking()
                    on behaviorEvent.PointOfInterestId equals poi.Id
                where behaviorEvent.TravelerUserId == travelerUserId
                    && (behaviorEvent.EventType == RecommendationEventType.Like
                        || behaviorEvent.EventType == RecommendationEventType.Dislike
                        || behaviorEvent.EventType == RecommendationEventType.Skip)
                group behaviorEvent by new { behaviorEvent.PointOfInterestId, poi.CategoryId } into grouped
                select new TravelerBehaviorRow(
                    grouped.Key.PointOfInterestId,
                    grouped.Key.CategoryId,
                    grouped.Count(behaviorEvent =>
                        behaviorEvent.EventType == RecommendationEventType.Like),
                    grouped.Count(behaviorEvent =>
                        behaviorEvent.EventType == RecommendationEventType.Dislike),
                    grouped.Count(behaviorEvent =>
                        behaviorEvent.EventType == RecommendationEventType.Skip)))
                .ToListAsync(cancellationToken);

            cache!.Set(key, rows, TimeSpan.FromSeconds(30));
        }

        var poiCounts = candidatePoiIdSet.Count == 0
            ? new Dictionary<long, PersonalBehaviorCounts>()
            : rows
                .Where(row => candidatePoiIdSet.Contains(row.PoiId))
                .ToDictionary(
                    row => row.PoiId,
                    row => new PersonalBehaviorCounts(row.LikeCount, row.DislikeCount, row.SkipCount));

        var categoryCounts = relevantCategoryIdSet.Count == 0
            ? new Dictionary<int, CategoryBehaviorCounts>()
            : rows
                .Where(row => relevantCategoryIdSet.Contains(row.CategoryId))
                .GroupBy(row => row.CategoryId)
                .ToDictionary(
                    group => group.Key,
                    group => new CategoryBehaviorCounts(
                        group.Sum(row => row.LikeCount),
                        group.Sum(row => row.DislikeCount),
                        group.Sum(row => row.SkipCount),
                        group.Count()));

        return new PersonalBehaviorAggregation(poiCounts, categoryCounts);
    }
}