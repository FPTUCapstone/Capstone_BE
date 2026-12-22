using System.Globalization;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Tours.Shared;

namespace TripMate.Application.Features.Tours.MarketPrices;

public sealed record GetTourMarketPriceSummariesQuery(IReadOnlyList<long> TourIds)
    : IRequest<Result<TourMarketPriceSummariesResponseDto>>
{
    public const int MaxTourIds = 50;
}

public sealed class GetTourMarketPriceSummariesQueryHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<GetTourMarketPriceSummariesQuery, Result<TourMarketPriceSummariesResponseDto>>
{
    public async Task<Result<TourMarketPriceSummariesResponseDto>> Handle(
        GetTourMarketPriceSummariesQuery request,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = dateTimeProvider.UtcNow.ToUniversalTime();

        long[] distinctIds = request.TourIds
            .Where(id => id > 0)
            .Distinct()
            .Take(GetTourMarketPriceSummariesQuery.MaxTourIds)
            .ToArray();

        if (distinctIds.Length == 0)
        {
            return Result.Success(new TourMarketPriceSummariesResponseDto([], now.UtcDateTime));
        }

        var publicTours = await dbContext.Tours
            .AsNoTracking()
            .Where(TourVisibility.PublicTour(now))
            .Where(tour => distinctIds.Contains(tour.Id))
            .Select(tour => new { tour.Id, tour.BasePrice })
            .ToListAsync(cancellationToken);

        if (publicTours.Count == 0)
        {
            return Result.Success(new TourMarketPriceSummariesResponseDto([], now.UtcDateTime));
        }

        long[] publicTourIds = publicTours.Select(tour => tour.Id).ToArray();

        var activeReferences = await dbContext.TourMarketPriceReferences
            .AsNoTracking()
            .Where(reference => publicTourIds.Contains(reference.TourId) && reference.IsActive)
            .Select(reference => new
            {
                reference.TourId,
                Snapshot = new MarketPriceReferenceSnapshot(
                    reference.Id,
                    reference.SourceName,
                    reference.ExternalTourTitle,
                    reference.ExternalUrl,
                    reference.PriceVnd,
                    reference.DurationDays,
                    reference.InclusionsSummary,
                    reference.Notes,
                    reference.ObservedAtUtc),
            })
            .ToListAsync(cancellationToken);

        Dictionary<long, List<MarketPriceReferenceSnapshot>> byTour = activeReferences
            .GroupBy(item => item.TourId)
            .ToDictionary(group => group.Key, group => group.Select(entry => entry.Snapshot).ToList());

        List<TourMarketPriceSummaryItemDto> items = [];
        foreach (var tour in publicTours.OrderBy(t => Array.IndexOf(distinctIds, t.Id)))
        {
            if (!byTour.TryGetValue(tour.Id, out List<MarketPriceReferenceSnapshot>? snapshots)
                || snapshots.Count == 0)
            {
                continue;
            }

            long tripMatePrice = TourMarketPriceCalculator.ToWholeVnd(tour.BasePrice);
            TourMarketPriceSummaryDto summary = TourMarketPriceCalculator.BuildSummary(tripMatePrice, snapshots);
            items.Add(new TourMarketPriceSummaryItemDto(
                tour.Id.ToString(CultureInfo.InvariantCulture),
                tripMatePrice,
                summary));
        }

        return Result.Success(new TourMarketPriceSummariesResponseDto(items, now.UtcDateTime));
    }
}