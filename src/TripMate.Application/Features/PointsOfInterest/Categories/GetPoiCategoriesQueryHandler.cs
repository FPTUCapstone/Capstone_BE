using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Categories;

public sealed record PoiCategorySummaryDto(int Id, string Name, int PoiCount);

public sealed record GetPoiCategoriesQuery : IRequest<Result<IReadOnlyList<PoiCategorySummaryDto>>>;

public sealed class GetPoiCategoriesQueryHandler(
    IApplicationDbContext db,
    IMemoryCache? cache = null)
    : IRequestHandler<GetPoiCategoriesQuery, Result<IReadOnlyList<PoiCategorySummaryDto>>>
{
    public async Task<Result<IReadOnlyList<PoiCategorySummaryDto>>> Handle(
        GetPoiCategoriesQuery request, CancellationToken cancellationToken)
    {
        if (cache is not null
            && cache.TryGetValue<IReadOnlyList<PoiCategorySummaryDto>>(PoiCatalogCache.CategoriesKey, out var cached)
            && cached is not null)
        {
            return Result.Success(cached);
        }

        if (PoiCatalogCache.TryGetCachedActiveCatalog(cache, out var catalog))
        {
            IReadOnlyList<PoiCategorySummaryDto> derived = catalog
                .GroupBy(p => new { p.CategoryId, p.CategoryName })
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key.CategoryId)
                .Select(group => new PoiCategorySummaryDto(group.Key.CategoryId, group.Key.CategoryName, group.Count()))
                .ToList();

            cache!.Set(PoiCatalogCache.CategoriesKey, derived, TimeSpan.FromMinutes(3));
            return Result.Success(derived);
        }

        if (cache is null)
        {
            return Result.Success(await LoadCategoriesAsync(cancellationToken));
        }

        await PoiCatalogCache.CategoriesLock.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue<IReadOnlyList<PoiCategorySummaryDto>>(PoiCatalogCache.CategoriesKey, out cached)
                && cached is not null)
            {
                return Result.Success(cached);
            }

            var categories = await LoadCategoriesAsync(cancellationToken);
            cache.Set(PoiCatalogCache.CategoriesKey, categories, TimeSpan.FromMinutes(3));
            return Result.Success(categories);
        }
        finally
        {
            PoiCatalogCache.CategoriesLock.Release();
        }
    }

    private async Task<IReadOnlyList<PoiCategorySummaryDto>> LoadCategoriesAsync(CancellationToken cancellationToken) =>
        await db.PointsOfInterest
            .AsNoTracking()
            .Where(p => p.Status == PointOfInterestStatus.Active)
            .GroupBy(p => new { p.CategoryId, p.Category.Name })
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key.CategoryId)
            .Select(group => new PoiCategorySummaryDto(group.Key.CategoryId, group.Key.Name, group.Count()))
            .ToListAsync(cancellationToken);
}