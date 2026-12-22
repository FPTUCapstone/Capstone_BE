using System.Globalization;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Tours.MarketPrices;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.Tours.MarketPrices;

public sealed record GetAdminTourMarketPriceListQuery(
    string? Keyword = null,
    bool OnlyMissing = false,
    int Page = 1,
    int PageSize = 20) : IRequest<Result<PagedAdminTourMarketPriceListDto>>
{
    public const int MaxPageSize = 50;
}

public sealed class GetAdminTourMarketPriceListQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<GetAdminTourMarketPriceListQuery, Result<PagedAdminTourMarketPriceListDto>>
{
    public async Task<Result<PagedAdminTourMarketPriceListDto>> Handle(
        GetAdminTourMarketPriceListQuery request,
        CancellationToken cancellationToken)
    {
        if (!AdminTourMarketPriceAccess.IsAllowed(currentUserService))
        {
            return Result.Failure<PagedAdminTourMarketPriceListDto>(
                TourMarketPriceErrorCodes.AccessRequired,
                "Staff or Administrator access is required.");
        }

        int page = Math.Max(1, request.Page);
        int pageSize = Math.Clamp(request.PageSize, 1, GetAdminTourMarketPriceListQuery.MaxPageSize);
        string? keyword = string.IsNullOrWhiteSpace(request.Keyword) ? null : request.Keyword.Trim();
        DateTimeOffset now = dateTimeProvider.UtcNow.ToUniversalTime();

        var query = dbContext.Tours
            .AsNoTracking()
            .Where(tour => tour.Status == TourStatus.Published
                || tour.Status == TourStatus.Approved
                || tour.Status == TourStatus.Pending);

        if (keyword is not null)
        {
            string pattern = keyword.ToLowerInvariant();
            query = query.Where(tour =>
                tour.Title.ToLower().Contains(pattern)
                || tour.DestinationSummary.ToLower().Contains(pattern)
                || tour.OperatorProfile.CompanyName.ToLower().Contains(pattern));
        }

        if (request.OnlyMissing)
        {
            query = query.Where(tour => !dbContext.TourMarketPriceReferences
                .Any(reference => reference.TourId == tour.Id && reference.IsActive));
        }

        int totalCount = await query.CountAsync(cancellationToken);
        int totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);

        var tours = await query
            .OrderByDescending(tour => tour.Status == TourStatus.Published)
            .ThenByDescending(tour => tour.UpdatedAtUtc)
            .ThenBy(tour => tour.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(tour => new
            {
                tour.Id,
                tour.Title,
                tour.DestinationSummary,
                OperatorName = tour.OperatorProfile.CompanyName,
                tour.Status,
                tour.DurationDays,
                tour.BasePrice,
            })
            .ToListAsync(cancellationToken);

        long[] tourIds = tours.Select(tour => tour.Id).ToArray();

        Dictionary<long, List<string>> destinationsByTour = tourIds.Length == 0
            ? []
            : (await dbContext.TourDestinations
                .AsNoTracking()
                .Where(link => tourIds.Contains(link.TourId))
                .OrderBy(link => link.SequenceNo)
                .Select(link => new { link.TourId, Name = link.Destination.Name })
                .ToListAsync(cancellationToken))
                .GroupBy(item => item.TourId)
                .ToDictionary(group => group.Key, group => group.Select(entry => entry.Name).ToList());

        var references = tourIds.Length == 0
            ? []
            : await dbContext.TourMarketPriceReferences
                .AsNoTracking()
                .Where(reference => tourIds.Contains(reference.TourId))
                .Select(reference => new
                {
                    reference.TourId,
                    reference.IsActive,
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

        var refsByTour = references
            .GroupBy(item => item.TourId)
            .ToDictionary(group => group.Key, group => group.ToList());

        AdminTourMarketPriceListItemDto[] items = tours.Select(tour =>
        {
            List<string> destinations = destinationsByTour.TryGetValue(tour.Id, out List<string>? found) && found.Count > 0
                ? found
                : (!string.IsNullOrWhiteSpace(tour.DestinationSummary) ? [tour.DestinationSummary.Trim()] : []);

            int totalRefCount = 0;
            List<MarketPriceReferenceSnapshot> activeSnapshots = [];
            if (refsByTour.TryGetValue(tour.Id, out var tourRefs))
            {
                totalRefCount = tourRefs.Count;
                activeSnapshots = tourRefs.Where(entry => entry.IsActive).Select(entry => entry.Snapshot).ToList();
            }

            long basePrice = TourMarketPriceCalculator.ToWholeVnd(tour.BasePrice);
            TourMarketPriceSummaryDto summary = TourMarketPriceCalculator.BuildSummary(basePrice, activeSnapshots);

            return new AdminTourMarketPriceListItemDto(
                tour.Id.ToString(CultureInfo.InvariantCulture),
                tour.Title,
                destinations,
                tour.OperatorName,
                tour.Status.ToString(),
                tour.DurationDays,
                basePrice,
                TourMarketPriceCalculator.Currency,
                totalRefCount,
                activeSnapshots.Count,
                summary);
        }).ToArray();

        return Result.Success(new PagedAdminTourMarketPriceListDto(
            page,
            pageSize,
            totalCount,
            totalPages,
            items,
            now.UtcDateTime));
    }
}

internal static class AdminTourMarketPriceAccess
{
    public static bool IsAllowed(ICurrentUserService currentUserService) =>
        currentUserService.UserId is > 0
        && (string.Equals(currentUserService.Role, nameof(UserRole.Staff), StringComparison.OrdinalIgnoreCase)
            || string.Equals(currentUserService.Role, nameof(UserRole.Administrator), StringComparison.OrdinalIgnoreCase));
}