using System.Globalization;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Tours.MarketPrices;

namespace TripMate.Application.Features.Admin.Tours.MarketPrices;

public sealed record GetAdminTourMarketPricesQuery(long TourId) : IRequest<Result<AdminTourMarketPricesDto>>;

public sealed class GetAdminTourMarketPricesQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<GetAdminTourMarketPricesQuery, Result<AdminTourMarketPricesDto>>
{
    public async Task<Result<AdminTourMarketPricesDto>> Handle(
        GetAdminTourMarketPricesQuery request,
        CancellationToken cancellationToken)
    {
        if (!AdminTourMarketPriceAccess.IsAllowed(currentUserService))
        {
            return Result.Failure<AdminTourMarketPricesDto>(
                TourMarketPriceErrorCodes.AccessRequired,
                "Staff or Administrator access is required.");
        }

        if (request.TourId <= 0)
        {
            return Result.Failure<AdminTourMarketPricesDto>(
                TourMarketPriceErrorCodes.TourNotFound,
                "Tour not found.");
        }

        var tour = await dbContext.Tours
            .AsNoTracking()
            .Where(candidate => candidate.Id == request.TourId)
            .Select(candidate => new
            {
                candidate.Id,
                candidate.Title,
                candidate.DestinationSummary,
                OperatorName = candidate.OperatorProfile.CompanyName,
                candidate.Status,
                candidate.DurationDays,
                candidate.BasePrice,
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (tour is null)
        {
            return Result.Failure<AdminTourMarketPricesDto>(
                TourMarketPriceErrorCodes.TourNotFound,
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

        var references = await dbContext.TourMarketPriceReferences
            .AsNoTracking()
            .Where(reference => reference.TourId == tour.Id)
            .OrderByDescending(reference => reference.IsActive)
            .ThenBy(reference => reference.PriceVnd)
            .ThenByDescending(reference => reference.ObservedAtUtc)
            .ThenBy(reference => reference.Id)
            .Select(reference => new
            {
                reference.Id,
                reference.TourId,
                reference.SourceName,
                reference.ExternalTourTitle,
                reference.ExternalUrl,
                reference.PriceVnd,
                reference.DurationDays,
                reference.InclusionsSummary,
                reference.Notes,
                reference.ObservedAtUtc,
                reference.IsActive,
                reference.CreatedAtUtc,
                reference.UpdatedAtUtc,
            })
            .ToListAsync(cancellationToken);

        long basePrice = TourMarketPriceCalculator.ToWholeVnd(tour.BasePrice);
        long tripMatePricePerDay = TourMarketPriceCalculator.PricePerDay(basePrice, tour.DurationDays);

        List<MarketPriceReferenceSnapshot> activeSnapshots = references
            .Where(item => item.IsActive)
            .Select(item => new MarketPriceReferenceSnapshot(
                item.Id,
                item.SourceName,
                item.ExternalTourTitle,
                item.ExternalUrl,
                item.PriceVnd,
                item.DurationDays,
                item.InclusionsSummary,
                item.Notes,
                item.ObservedAtUtc))
            .ToList();

        TourMarketPriceSummaryDto summary = TourMarketPriceCalculator.BuildSummary(basePrice, activeSnapshots);

        AdminTourMarketPriceReferenceDto[] dtos = references.Select(item =>
        {
            long externalPrice = TourMarketPriceCalculator.ToWholeVnd(item.PriceVnd);
            long perDay = TourMarketPriceCalculator.PricePerDay(externalPrice, item.DurationDays);
            long diffVnd = externalPrice - basePrice;
            decimal? diffPercent = TourMarketPriceCalculator.ComputeDiffPercent(basePrice, externalPrice);

            return new AdminTourMarketPriceReferenceDto(
                item.Id.ToString(CultureInfo.InvariantCulture),
                item.TourId.ToString(CultureInfo.InvariantCulture),
                item.SourceName,
                item.ExternalTourTitle,
                item.ExternalUrl,
                externalPrice,
                TourMarketPriceCalculator.Currency,
                item.DurationDays,
                perDay,
                diffVnd,
                diffPercent,
                item.InclusionsSummary,
                item.Notes,
                item.ObservedAtUtc.UtcDateTime,
                item.IsActive,
                item.CreatedAtUtc.UtcDateTime,
                item.UpdatedAtUtc.UtcDateTime);
        }).ToArray();

        return Result.Success(new AdminTourMarketPricesDto(
            tour.Id.ToString(CultureInfo.InvariantCulture),
            tour.Title,
            destinations,
            tour.OperatorName,
            tour.Status.ToString(),
            tour.DurationDays,
            basePrice,
            tripMatePricePerDay,
            TourMarketPriceCalculator.Currency,
            summary,
            dtos,
            TourMarketPriceCalculator.BuildQuickSearchLinks(tour.Title, destinations),
            dateTimeProvider.UtcNow.UtcDateTime));
    }
}