using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.Tours.Review.PendingChangesQueue;

/// <summary>
/// Combines first-time Pending tours and PendingReview draft versions into one paginated list
/// (spec TM-82 §5.6). Each side is queried and ordered by SubmittedAtUtc/UpdatedAtUtc separately
/// (EF can translate each one on its own; a single SQL-translatable UNION across the two distinct
/// entity shapes is not practical here), then the two ordered, bounded candidate sets are merged
/// and paged in memory — acceptable for a moderation queue's expected size, not a full-table scan.
/// </summary>
public sealed class GetModerationQueueQueryHandler(IApplicationDbContext dbContext, ICurrentUserService currentUser)
    : IRequestHandler<GetModerationQueueQuery, Result<ModerationQueueResponse>>
{
    public async Task<Result<ModerationQueueResponse>> Handle(
        GetModerationQueueQuery request, CancellationToken cancellationToken)
    {
        if (!await StaffReviewAccess.IsActiveStaffAsync(dbContext, currentUser, cancellationToken))
        {
            return Result.Failure<ModerationQueueResponse>(
                OperatorTourErrorCodes.AdminAccessRequired, "Active Staff access is required.");
        }

        var pendingTours = dbContext.Tours.AsNoTracking().Where(tour => tour.Status == TourStatus.Pending);
        var pendingDrafts = dbContext.TourPendingChangeSets.AsNoTracking()
            .Where(changeSet => changeSet.Status == TourPendingChangeStatus.PendingReview);

        var pattern = TourReviewKeyword.ToLikePattern(request.Keyword);
        if (pattern is not null)
        {
            pendingTours = pendingTours.Where(tour =>
                EF.Functions.Like(tour.Title, pattern, TourReviewKeyword.LikeEscape)
                || EF.Functions.Like(tour.OperatorProfile.CompanyName, pattern, TourReviewKeyword.LikeEscape));
            pendingDrafts = pendingDrafts.Where(changeSet =>
                EF.Functions.Like(changeSet.Title, pattern, TourReviewKeyword.LikeEscape)
                || EF.Functions.Like(changeSet.Tour.OperatorProfile.CompanyName, pattern, TourReviewKeyword.LikeEscape));
        }

        int totalCount = await pendingTours.CountAsync(cancellationToken)
            + await pendingDrafts.CountAsync(cancellationToken);

        if (!PaginationPolicy.TryComputeOffset(request.Page, request.PageSize, out var offset) || offset >= totalCount)
        {
            return Result.Success(new ModerationQueueResponse([], request.Page, request.PageSize, totalCount));
        }

        // Phase 1: Merge only lightweight sort keys across both queues bounded by the page window,
        // avoiding hydrating schedules or deserializing SchedulesJson for skipped rows.
        int boundedWindow = (int)Math.Min((long)offset + request.PageSize, totalCount);
        var newKeys = await pendingTours
            .OrderBy(tour => tour.SubmittedAtUtc).ThenBy(tour => tour.Id)
            .Take(boundedWindow)
            .Select(tour => new ModerationKey(tour.Id, ModerationQueueKinds.NewSubmission, tour.SubmittedAtUtc))
            .ToListAsync(cancellationToken);
        var draftKeys = await pendingDrafts
            .OrderBy(changeSet => changeSet.SubmittedAtUtc).ThenBy(changeSet => changeSet.Id)
            .Take(boundedWindow)
            .Select(changeSet => new ModerationKey(changeSet.Id, ModerationQueueKinds.DraftVersion, changeSet.SubmittedAtUtc))
            .ToListAsync(cancellationToken);

        var pageKeys = newKeys.Concat(draftKeys)
            .OrderBy(item => item.SubmittedAtUtc)
            .ThenBy(item => item.Kind, StringComparer.Ordinal)
            .ThenBy(item => item.Id)
            .Skip(offset)
            .Take(request.PageSize)
            .ToList();

        // Phase 2: Hydrate full DTOs only for the winning <= PageSize IDs.
        var pageTourIds = pageKeys
            .Where(item => item.Kind == ModerationQueueKinds.NewSubmission)
            .Select(item => item.Id)
            .ToArray();
        var pageDraftIds = pageKeys
            .Where(item => item.Kind == ModerationQueueKinds.DraftVersion)
            .Select(item => item.Id)
            .ToArray();

        Dictionary<long, ModerationQueueItem> hydratedTours = pageTourIds.Length == 0
            ? []
            : await dbContext.Tours.AsNoTracking()
                .Where(tour => pageTourIds.Contains(tour.Id))
                .Select(tour => new ModerationQueueItem(
                    tour.Id, tour.Id, ModerationQueueKinds.NewSubmission, tour.OperatorUserId, tour.Title,
                    tour.Status.ToString(), tour.SubmittedAtUtc, tour.OperatorProfile.CompanyName,
                    tour.DestinationSummary, tour.BasePrice,
                    tour.Schedules.OrderBy(schedule => schedule.StartAtUtc)
                        .Select(schedule => (DateTimeOffset?)schedule.StartAtUtc).FirstOrDefault()))
                .ToDictionaryAsync(item => item.Id, cancellationToken);

        Dictionary<long, ModerationQueueItem> hydratedDrafts = pageDraftIds.Length == 0
            ? []
            : (await dbContext.TourPendingChangeSets.AsNoTracking()
                .Where(changeSet => pageDraftIds.Contains(changeSet.Id))
                .Select(changeSet => new
                {
                    changeSet.Id,
                    changeSet.TourId,
                    changeSet.SubmittedByUserId,
                    changeSet.Title,
                    Status = changeSet.Status.ToString(),
                    changeSet.SubmittedAtUtc,
                    CompanyName = changeSet.Tour.OperatorProfile.CompanyName,
                    changeSet.DestinationSummary,
                    changeSet.BasePrice,
                    changeSet.SchedulesJson,
                })
                .ToListAsync(cancellationToken))
                .ToDictionary(
                    changeSet => changeSet.Id,
                    changeSet => new ModerationQueueItem(
                        changeSet.Id, changeSet.TourId, ModerationQueueKinds.DraftVersion,
                        changeSet.SubmittedByUserId, changeSet.Title, changeSet.Status,
                        changeSet.SubmittedAtUtc, changeSet.CompanyName,
                        changeSet.DestinationSummary, changeSet.BasePrice,
                        GetProposedDeparture(changeSet.SchedulesJson)));

        var merged = new List<ModerationQueueItem>(pageKeys.Count);
        foreach (var key in pageKeys)
        {
            if (key.Kind == ModerationQueueKinds.NewSubmission && hydratedTours.TryGetValue(key.Id, out var tourItem))
            {
                merged.Add(tourItem);
            }
            else if (key.Kind == ModerationQueueKinds.DraftVersion && hydratedDrafts.TryGetValue(key.Id, out var draftItem))
            {
                merged.Add(draftItem);
            }
        }

        return Result.Success(new ModerationQueueResponse(merged, request.Page, request.PageSize, totalCount));
    }

    private sealed record ModerationKey(long Id, string Kind, DateTimeOffset? SubmittedAtUtc);

    private static DateTimeOffset? GetProposedDeparture(string schedulesJson) =>
        PendingChangePayload.DeserializeSchedules(schedulesJson).Min(schedule => (DateTimeOffset?)schedule.StartAtUtc);
}