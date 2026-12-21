using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.List;

public sealed class ListOperatorToursQueryHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock)
    : IRequestHandler<ListOperatorToursQuery, Result<OperatorTourListResponse>>
{
    public async Task<Result<OperatorTourListResponse>> Handle(
        ListOperatorToursQuery request,
        CancellationToken cancellationToken)
    {
        if (!currentUser.UserId.HasValue)
        {
            return AccessDenied();
        }

        long operatorId = currentUser.UserId.Value;
        bool eligible = await dbContext.OperatorProfiles.AsNoTracking().AnyAsync(profile =>
            profile.UserId == operatorId &&
            profile.ApprovalStatus == OperatorApprovalStatus.Approved &&
            profile.User.Role == UserRole.TourOperator &&
            profile.User.Status == AccountStatus.Active,
            cancellationToken);
        if (!eligible)
        {
            return AccessDenied();
        }

        int page = PaginationPolicy.NormalizePage(request.Page);
        int pageSize = PaginationPolicy.ClampPageSize(request.PageSize, ListOperatorToursQuery.MaxPageSize);
        DateTimeOffset now = clock.UtcNow;

        var operatorScope = dbContext.Tours.AsNoTracking().Where(tour => tour.OperatorUserId == operatorId);

        // Compute status tab counts across the operator's catalogue in a single lightweight projection.
        var statusSnapshots = await operatorScope
            .Select(tour => new { tour.Status, tour.PublishedAtUtc })
            .ToListAsync(cancellationToken);

        int draftCount = 0, pendingCount = 0, approvedCount = 0, publishedCount = 0, inactiveCount = 0, rejectedCount = 0;
        foreach (var snap in statusSnapshots)
        {
            bool isLivePublished = snap.Status == TourStatus.Published
                || (snap.Status == TourStatus.Approved && snap.PublishedAtUtc.HasValue && snap.PublishedAtUtc.Value <= now);
            if (isLivePublished)
            {
                publishedCount++;
            }
            else if (snap.Status == TourStatus.Approved)
            {
                approvedCount++;
            }
            else if (snap.Status == TourStatus.Draft)
            {
                draftCount++;
            }
            else if (snap.Status == TourStatus.Pending)
            {
                pendingCount++;
            }
            else if (snap.Status == TourStatus.Inactive)
            {
                inactiveCount++;
            }
            else if (snap.Status == TourStatus.Rejected)
            {
                rejectedCount++;
            }
        }

        var statusCounts = new OperatorTourStatusCountsDto(
            statusSnapshots.Count,
            draftCount,
            pendingCount,
            approvedCount,
            publishedCount,
            inactiveCount,
            rejectedCount);

        var query = operatorScope;
        if (ListOperatorToursQueryValidator.TryParseStatus(request.EffectiveStatus, out TourStatus effectiveStatus))
        {
            query = effectiveStatus switch
            {
                TourStatus.Published => query.Where(tour =>
                    tour.Status == TourStatus.Published
                    || (tour.Status == TourStatus.Approved && tour.PublishedAtUtc.HasValue && tour.PublishedAtUtc.Value <= now)),
                TourStatus.Approved => query.Where(tour =>
                    tour.Status == TourStatus.Approved && (!tour.PublishedAtUtc.HasValue || tour.PublishedAtUtc.Value > now)),
                _ => query.Where(tour => tour.Status == effectiveStatus),
            };
        }
        else if (ListOperatorToursQueryValidator.TryParseStatus(request.Status, out TourStatus status))
        {
            query = query.Where(tour => tour.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            var normalizedCode = term.StartsWith("TP-", StringComparison.OrdinalIgnoreCase)
                || term.StartsWith("TR-", StringComparison.OrdinalIgnoreCase)
                ? term[3..]
                : term;
            var hasNumericId = long.TryParse(normalizedCode, out var tourIdFilter) && tourIdFilter > 0;
            query = query.Where(tour =>
                tour.Title.Contains(term)
                || tour.DestinationSummary.Contains(term)
                || (hasNumericId && tour.Id == tourIdFilter));
        }

        int totalCount = await query.CountAsync(cancellationToken);
        List<OperatorTourListItemDto> items = !PaginationPolicy.TryComputeOffset(page, pageSize, out var offset) || offset >= totalCount
            ? []
            : await query
                .OrderByDescending(tour => tour.UpdatedAtUtc)
                .ThenByDescending(tour => tour.Id)
                .Skip(offset)
                .Take(pageSize)
                .Select(tour => new OperatorTourListItemDto(
                    tour.Id,
                    tour.Title,
                    tour.Status.ToString(),
                    tour.BasePrice,
                    tour.DurationDays,
                    tour.VersionNo,
                    tour.UpdatedAtUtc,
                    tour.Schedules
                        .Where(schedule => schedule.Status == TourScheduleStatus.Scheduled && schedule.StartAtUtc > now)
                        .OrderBy(schedule => schedule.StartAtUtc)
                        .Select(schedule => (DateTimeOffset?)schedule.StartAtUtc)
                        .FirstOrDefault(),
                    tour.DestinationSummary)
                {
                    PublishedAtUtc = tour.PublishedAtUtc,
                    RejectionReason = tour.RejectionReason,
                    UpcomingDepartureCount = tour.Schedules.Count(schedule =>
                        schedule.Status == TourScheduleStatus.Scheduled && schedule.StartAtUtc > now),
                    CompletedDepartureCount = tour.Schedules.Count(schedule =>
                        schedule.Status == TourScheduleStatus.Completed
                        || (schedule.Status == TourScheduleStatus.Scheduled && schedule.EndAtUtc <= now)),
                    TotalDepartureCount = tour.Schedules.Count,
                })
                .ToListAsync(cancellationToken);
        List<long> missingDestinationTourIds = items
            .Where(item => string.IsNullOrWhiteSpace(item.Destination))
            .Select(item => item.Id)
            .ToList();
        if (missingDestinationTourIds.Count > 0)
        {
            var destinationRows = await dbContext.TourDestinations
                .AsNoTracking()
                .Where(link => missingDestinationTourIds.Contains(link.TourId))
                .OrderBy(link => link.SequenceNo)
                .Select(link => new { link.TourId, Name = link.Destination.Name })
                .ToListAsync(cancellationToken);

            var destinationLookup = destinationRows
                .GroupBy(row => row.TourId)
                .ToDictionary(
                    group => group.Key,
                    group => string.Join(", ", group.Select(row => row.Name).Where(name => !string.IsNullOrWhiteSpace(name))));

            items = items
                .Select(item =>
                {
                    if (!string.IsNullOrWhiteSpace(item.Destination))
                    {
                        return item;
                    }

                    return destinationLookup.TryGetValue(item.Id, out string? fallbackDestination)
                        && !string.IsNullOrWhiteSpace(fallbackDestination)
                        ? item with { Destination = fallbackDestination }
                        : item;
                })
                .ToList();
        }

        return Result.Success(new OperatorTourListResponse(items, page, pageSize, totalCount)
        {
            StatusCounts = statusCounts,
        });
    }

    private static Result<OperatorTourListResponse> AccessDenied() =>
        Result.Failure<OperatorTourListResponse>(
            OperatorTourErrorCodes.AccessRequired,
            "An active approved Tour Operator account is required.");
}