using System.Globalization;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Tours.Shared;

namespace TripMate.Application.Features.Tours.MarketPrices;

public sealed record GetTourMarketPricesQuery(long TourId) : IRequest<Result<TourMarketComparisonDto>>;

public sealed class GetTourMarketPricesQueryHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<GetTourMarketPricesQuery, Result<TourMarketComparisonDto>>
{
    public async Task<Result<TourMarketComparisonDto>> Handle(
        GetTourMarketPricesQuery request,
        CancellationToken cancellationToken)
    {
        if (request.TourId <= 0)
        {
            return Result.Failure<TourMarketComparisonDto>(
                TourErrorCodes.NotFound,
                "Tour not found.");
        }

        DateTimeOffset now = dateTimeProvider.UtcNow.ToUniversalTime();

        var tour = await dbContext.Tours
            .AsNoTracking()
            .Where(TourVisibility.PublicTour(now))
            .Where(candidate => candidate.Id == request.TourId)
            .Select(candidate => new
            {
                candidate.Id,
                candidate.Title,
                candidate.DestinationSummary,
                candidate.DurationDays,
                candidate.BasePrice,
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (tour is null)
        {
            return Result.Failure<TourMarketComparisonDto>(
                TourErrorCodes.NotFound,
                "Tour not found.");
        }

        List<string> destinations = await dbContext.TourDestinations
            .AsNoTracking()
            .Where(link => link.TourId == tour.Id)
            .OrderBy(link => link.SequenceNo)
            .Select(link => link.Destination.Name)
            .ToListAsync(cancellationToken);

        if (destinations.Count == 0 && !string.IsNullOrWhiteSpace(tour.DestinationSummary))
        {
            destinations = [tour.DestinationSummary.Trim()];
        }

        List<MarketPriceReferenceSnapshot> snapshots = await dbContext.TourMarketPriceReferences
            .AsNoTracking()
            .Where(reference => reference.TourId == tour.Id && reference.IsActive)
            .OrderBy(reference => reference.PriceVnd)
            .ThenByDescending(reference => reference.ObservedAtUtc)
            .ThenBy(reference => reference.Id)
            .Select(reference => new MarketPriceReferenceSnapshot(
                reference.Id,
                reference.SourceName,
                reference.ExternalTourTitle,
                reference.ExternalUrl,
                reference.PriceVnd,
                reference.DurationDays,
                reference.InclusionsSummary,
                reference.Notes,
                reference.ObservedAtUtc))
            .ToListAsync(cancellationToken);

        long tripMatePrice = TourMarketPriceCalculator.ToWholeVnd(tour.BasePrice);
        long tripMatePricePerDay = TourMarketPriceCalculator.PricePerDay(tripMatePrice, tour.DurationDays);
        TourMarketPriceSummaryDto summary = TourMarketPriceCalculator.BuildSummary(tripMatePrice, snapshots);
        TourMarketPriceReferenceDto[] references = snapshots
            .Select(snapshot => TourMarketPriceCalculator.MapReference(snapshot, tripMatePrice))
            .ToArray();
        IReadOnlyList<ExternalTourSearchLinkDto> quickSearchLinks =
            TourMarketPriceCalculator.BuildQuickSearchLinks(tour.Title, destinations);

        return Result.Success(new TourMarketComparisonDto(
            tour.Id.ToString(CultureInfo.InvariantCulture),
            tour.Title,
            destinations,
            tour.DurationDays,
            tripMatePrice,
            tripMatePricePerDay,
            TourMarketPriceCalculator.Currency,
            summary,
            references,
            quickSearchLinks,
            now.UtcDateTime));
    }
}