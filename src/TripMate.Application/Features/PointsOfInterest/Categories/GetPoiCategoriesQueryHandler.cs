using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.PointsOfInterest.Categories;

public sealed record PoiCategorySummaryDto(int Id, string Name, int PoiCount);

public sealed record GetPoiCategoriesQuery : IRequest<Result<IReadOnlyList<PoiCategorySummaryDto>>>;

public sealed class GetPoiCategoriesQueryHandler(IApplicationDbContext db)
    : IRequestHandler<GetPoiCategoriesQuery, Result<IReadOnlyList<PoiCategorySummaryDto>>>
{
    public async Task<Result<IReadOnlyList<PoiCategorySummaryDto>>> Handle(
        GetPoiCategoriesQuery request, CancellationToken cancellationToken)
    {
        IReadOnlyList<PoiCategorySummaryDto> categories = await db.PointsOfInterest
            .AsNoTracking()
            .Where(p => p.Status == PointOfInterestStatus.Active)
            .GroupBy(p => new { p.CategoryId, p.Category.Name })
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key.CategoryId)
            .Select(group => new PoiCategorySummaryDto(group.Key.CategoryId, group.Key.Name, group.Count()))
            .ToListAsync(cancellationToken);
        return Result.Success(categories);
    }
}