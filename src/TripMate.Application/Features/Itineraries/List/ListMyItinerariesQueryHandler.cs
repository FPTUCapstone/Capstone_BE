using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Itineraries.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Itineraries.List;

/// <summary>
/// Lists the current version of every itinerary the Traveler can open with the detail query: the
/// ones they own and the ones shared through an active group membership.
/// </summary>
public sealed class ListMyItinerariesQueryHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider clock)
    : IRequestHandler<ListMyItinerariesQuery, Result<ItinerarySummaryPage>>
{
    public async Task<Result<ItinerarySummaryPage>> Handle(
        ListMyItinerariesQuery request,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await dbContext.ExecuteInSerializableTransactionAsync(
                    token => ReadAsync(request, token), cancellationToken);
            }
            catch (Exception exception) when (attempt < 3 && dbContext.IsDeadlock(exception))
            {
                dbContext.ClearTrackedEntities();
            }
        }
    }

    private async Task<Result<ItinerarySummaryPage>> ReadAsync(
        ListMyItinerariesQuery request,
        CancellationToken cancellationToken)
    {
        var travelerUserId = request.TravelerUserId;
        var ownedRequestIds = dbContext.Itineraries
            .Where(itinerary => itinerary.TravelerUserId == travelerUserId
                && itinerary.SchedulingRequestId != null)
            .Select(itinerary => itinerary.SchedulingRequestId);
        var joinedGroups = dbContext.TravelGroups
            .Where(group => group.Status == TravelGroupStatus.Active
                && group.GroupMembers.Any(member =>
                    member.UserId == travelerUserId
                    && member.Status == GroupMemberStatus.Active));
        var groupRequestIds = joinedGroups
            .Where(group => group.Itinerary.SchedulingRequestId != null)
            .Select(group => group.Itinerary.SchedulingRequestId);
        // A group of a multi-day trip shares every day of it, not only the day it was created on.
        var groupTripRequestIds = dbContext.SchedulingRequests
            .Where(schedulingRequest => schedulingRequest.TripId != null
                && joinedGroups.Any(group => group.TripId == schedulingRequest.TripId))
            .Select(schedulingRequest => (long?)schedulingRequest.Id);

        var accessible = dbContext.Itineraries
            .AsNoTracking()
            .Where(itinerary =>
                (itinerary.SchedulingRequestId == null && itinerary.TravelerUserId == travelerUserId)
                || (itinerary.SchedulingRequestId != null
                    && (ownedRequestIds.Contains(itinerary.SchedulingRequestId)
                        || groupRequestIds.Contains(itinerary.SchedulingRequestId)
                        || groupTripRequestIds.Contains(itinerary.SchedulingRequestId))
                    && !dbContext.Itineraries.Any(newer =>
                        newer.SchedulingRequestId == itinerary.SchedulingRequestId
                        && (newer.Version > itinerary.Version
                            || (newer.Version == itinerary.Version && newer.Id > itinerary.Id)))));

        var openSession = await FindOpenSessionAsync(travelerUserId, cancellationToken);
        var trips = new Dictionary<long, GroupedTrip>();
        if (request.GroupTrips)
        {
            // One row per trip: the other days leave the set before it is counted and paged.
            trips = await GroupTripsAsync(accessible, travelerUserId, openSession, cancellationToken);
            var hiddenIds = trips.Values.SelectMany(trip => trip.HiddenItineraryIds).ToArray();
            accessible = accessible.Where(itinerary => !hiddenIds.Contains(itinerary.Id));
        }

        var totalCount = await accessible.CountAsync(cancellationToken);
        var offset = (long)(request.Page - 1) * request.PageSize;
        var openItineraryId = openSession?.ItineraryId;
        var openRequestId = openSession?.SchedulingRequestId;
        var nowUtc = clock.UtcNow;

        var sortByNewest = string.Equals(
            request.Sort?.Trim(),
            ListMyItinerariesQuery.NewestSort,
            StringComparison.OrdinalIgnoreCase);

        // The default order puts the trip in progress first, then Active trips that have not ended
        // yet (soonest first), then drafts with the one just planned or regenerated on top (a new
        // version gets a new id), then everything else from the newest start. `sort=newest` orders
        // strictly by descending itinerary id so freshly created or regenerated plans appear first.
        var ordered = sortByNewest
            ? accessible.OrderByDescending(itinerary => itinerary.Id)
            : accessible
                .OrderByDescending(itinerary => itinerary.Id == openItineraryId
                    || (openRequestId != null && itinerary.SchedulingRequestId == openRequestId))
                .ThenByDescending(itinerary => itinerary.Status == Itinerary.ActiveStatus
                    && itinerary.ValidToUtc != null
                    && itinerary.ValidToUtc >= nowUtc)
                .ThenBy(itinerary => itinerary.Status == Itinerary.ActiveStatus
                    && itinerary.ValidToUtc != null
                    && itinerary.ValidToUtc >= nowUtc
                        ? itinerary.ValidFromUtc
                        : null)
                .ThenByDescending(itinerary => itinerary.Status == Itinerary.DraftStatus)
                .ThenByDescending(itinerary => itinerary.Status == Itinerary.DraftStatus
                    ? itinerary.Id
                    : (long?)null)
                .ThenBy(itinerary => itinerary.ValidFromUtc == null)
                .ThenByDescending(itinerary => itinerary.ValidFromUtc)
                .ThenByDescending(itinerary => itinerary.Id);

        var summaries = offset >= totalCount
            ? []
            : await ordered
                .Skip((int)offset)
                .Take(request.PageSize)
                .Select(itinerary => new ItinerarySummaryResponse(
                    itinerary.Id,
                    itinerary.SchedulingRequestId,
                    // A day of a trip is named after the trip; clients add "Ngày x/y".
                    itinerary.SchedulingRequest != null && itinerary.SchedulingRequest.Trip != null
                        && itinerary.SchedulingRequest.Trip.Title != null
                        ? itinerary.SchedulingRequest.Trip.Title
                        : itinerary.Title,
                    itinerary.Version,
                    itinerary.Status,
                    itinerary.ValidFromUtc,
                    itinerary.ValidToUtc,
                    itinerary.TravelerUserId == travelerUserId,
                    itinerary.Items.Count(item => item.Kind == ItineraryItemKind.Visit),
                    null,
                    itinerary.CreatedAtUtc,
                    itinerary.SchedulingRequest != null
                        ? (TransportMode?)itinerary.SchedulingRequest.TransportMode
                        : null,
                    null,
                    itinerary.SchedulingRequest != null ? itinerary.SchedulingRequest.TripId : null,
                    itinerary.SchedulingRequest != null ? itinerary.SchedulingRequest.DayNo : null,
                    itinerary.SchedulingRequest != null && itinerary.SchedulingRequest.Trip != null
                        ? (int?)itinerary.SchedulingRequest.Trip.DayCount
                        : null))
                .ToListAsync(cancellationToken);

        IReadOnlyDictionary<long, IReadOnlyList<string>> previewLookup =
            new Dictionary<long, IReadOnlyList<string>>();
        var planFacts = new Dictionary<long, PlanFacts>();
        var finishedIds = new HashSet<long>();
        if (summaries.Count > 0)
        {
            var itineraryIds = summaries.Select(summary => summary.ItineraryId).ToArray();
            // The itinerary row stays Active after a trip ends. A route this traveler finished cannot be
            // navigated again (the start command refuses it with the same rule), so it is no longer
            // upcoming. A trip stopped early can be restarted and stays Active.
            finishedIds = (await dbContext.TripSessions
                .AsNoTracking()
                .Where(session => session.TravelerUserId == travelerUserId
                    && itineraryIds.Contains(session.ItineraryId)
                    && session.EndedAtUtc != null
                    && session.CompletionReason == TripSession.RouteFinishedReason)
                .Select(session => session.ItineraryId)
                .ToListAsync(cancellationToken))
                .ToHashSet();
            planFacts = await dbContext.Itineraries
                .AsNoTracking()
                .Where(itinerary => itineraryIds.Contains(itinerary.Id))
                .Select(itinerary => new PlanFacts(
                    itinerary.Id,
                    itinerary.Items.Sum(item => item.EstimatedCost ?? 0m),
                    itinerary.SchedulingRequest != null ? itinerary.SchedulingRequest.StartAtUtc : null,
                    itinerary.SchedulingRequest != null ? itinerary.SchedulingRequest.AvailableMinutes : 0,
                    itinerary.ValidToUtc))
                .ToDictionaryAsync(facts => facts.ItineraryId, cancellationToken);
            var stopRows = await dbContext.ItineraryItems
                .AsNoTracking()
                .Where(item => itineraryIds.Contains(item.ItineraryId)
                    && item.Kind == ItineraryItemKind.Visit
                    && item.PointOfInterest != null)
                .OrderBy(item => item.ItineraryId)
                .ThenBy(item => item.SequenceNo)
                .Select(item => new { item.ItineraryId, Name = item.PointOfInterest!.Name })
                .ToListAsync(cancellationToken);

            previewLookup = stopRows
                .GroupBy(row => row.ItineraryId)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<string>)group
                        .Select(row => row.Name?.Trim())
                        .Where(name => !string.IsNullOrWhiteSpace(name))
                        .Take(3)
                        .Select(name => name!)
                        .ToArray());
        }

        var items = summaries
            .Select(summary =>
            {
                var updated = openSession is not null && IsSameTrip(summary, openSession)
                    ? summary with { OpenNavigationSessionId = openSession.SessionId }
                    : summary;
                var row = updated with
                {
                    Status = summary.Status == Itinerary.ActiveStatus && finishedIds.Contains(summary.ItineraryId)
                        ? Itinerary.CompletedStatus
                        : summary.Status,
                    PreviewStopNames = previewLookup.TryGetValue(summary.ItineraryId, out var names)
                        ? names
                        : [],
                    TotalEstimatedCost = planFacts.GetValueOrDefault(summary.ItineraryId)?.EstimatedCost,
                    LateMinutes = planFacts.GetValueOrDefault(summary.ItineraryId)?.LateMinutes,
                };
                return row.TripId is { } tripId && trips.TryGetValue(tripId, out var trip)
                    ? row with
                    {
                        Status = trip.Status,
                        ValidFrom = trip.ValidFrom,
                        ValidTo = trip.ValidTo,
                        StopCount = trip.StopCount,
                        TotalEstimatedCost = trip.EstimatedCost,
                        LateMinutes = trip.LateMinutes,
                    }
                    : row;
            })
            .ToList();

        return Result.Success(new ItinerarySummaryPage(
            items,
            request.Page,
            request.PageSize,
            totalCount));
    }

    /// <summary>
    /// Per trip among the itineraries the traveler can open: the day that stands for it (the one being navigated,
    /// else today in the trip's time zone, else the next one, else the last), and what the row says for all of them.
    /// </summary>
    private async Task<Dictionary<long, GroupedTrip>> GroupTripsAsync(
        IQueryable<Itinerary> accessible,
        long travelerUserId,
        OpenSession? openSession,
        CancellationToken cancellationToken)
    {
        var days = await accessible
            .Where(itinerary => itinerary.SchedulingRequest != null && itinerary.SchedulingRequest.TripId != null)
            .Select(itinerary => new TripDayRow(
                itinerary.Id,
                itinerary.SchedulingRequestId!.Value,
                itinerary.SchedulingRequest!.TripId!.Value,
                itinerary.SchedulingRequest.DayNo!.Value,
                itinerary.SchedulingRequest.Trip!.StartDate,
                itinerary.SchedulingRequest.Trip.TimeZoneId,
                itinerary.Status,
                itinerary.ValidFromUtc,
                itinerary.ValidToUtc,
                itinerary.Items.Count(item => item.Kind == ItineraryItemKind.Visit),
                itinerary.Items.Sum(item => item.EstimatedCost ?? 0m),
                itinerary.SchedulingRequest.StartAtUtc,
                itinerary.SchedulingRequest.AvailableMinutes))
            .ToListAsync(cancellationToken);
        if (days.Count == 0)
        {
            return [];
        }

        var ids = days.Select(day => day.ItineraryId).ToArray();
        var finished = (await dbContext.TripSessions
            .AsNoTracking()
            .Where(session => session.TravelerUserId == travelerUserId
                && ids.Contains(session.ItineraryId)
                && session.EndedAtUtc != null
                && session.CompletionReason == TripSession.RouteFinishedReason)
            .Select(session => session.ItineraryId)
            .ToListAsync(cancellationToken))
            .ToHashSet();

        return days
            .GroupBy(day => day.TripId)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var ordered = group.OrderBy(day => day.DayNo).ToArray();
                    var timeZone = TimeZoneInfo.FindSystemTimeZoneById(ordered[0].TimeZoneId);
                    var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, timeZone).DateTime);
                    var shown = ordered.FirstOrDefault(day => day.ItineraryId == openSession?.ItineraryId
                            || day.RequestId == openSession?.SchedulingRequestId)
                        ?? ordered.FirstOrDefault(day => day.StartDate.AddDays(day.DayNo - 1) >= today)
                        ?? ordered[^1];
                    var statuses = ordered
                        .Select(day => day.Status == Itinerary.ActiveStatus && finished.Contains(day.ItineraryId)
                            ? Itinerary.CompletedStatus
                            : day.Status)
                        .ToArray();
                    var status = statuses.Contains(Itinerary.ActiveStatus) ? Itinerary.ActiveStatus
                        : statuses.Contains(Itinerary.DraftStatus) ? Itinerary.DraftStatus
                        : statuses.All(value => value == Itinerary.CancelledStatus) ? Itinerary.CancelledStatus
                        : Itinerary.CompletedStatus;
                    return new GroupedTrip(
                        ordered.Where(day => day != shown).Select(day => day.ItineraryId).ToArray(),
                        status,
                        ordered.Min(day => day.ValidFrom),
                        ordered.Max(day => day.ValidTo),
                        ordered.Sum(day => day.StopCount),
                        ordered.Sum(day => day.EstimatedCost),
                        ordered.Max(day => ItineraryOverflowDto.LateMinutesOf(
                            day.ValidTo, day.StartAt.AddMinutes(day.AvailableMinutes))));
                });
    }

    private async Task<OpenSession?> FindOpenSessionAsync(
        long travelerUserId,
        CancellationToken cancellationToken)
    {
        var nowUtc = clock.UtcNow;
        return await dbContext.TripSessions
            .AsNoTracking()
            .Where(session => session.TravelerUserId == travelerUserId
                && session.EndedAtUtc == null
                && (session.FsmState == TripSession.NavigatingState
                    || session.FsmState == TripSession.ExploringState)
                && (session.ExpiresAtUtc == null || session.ExpiresAtUtc > nowUtc))
            .Select(session => new OpenSession(
                session.Id,
                session.ItineraryId,
                session.Itinerary.SchedulingRequestId))
            .FirstOrDefaultAsync(cancellationToken);
    }

    // A session freezes the version it started on; a later version of the same scheduling
    // request is still the same trip.
    private static bool IsSameTrip(ItinerarySummaryResponse summary, OpenSession session) =>
        summary.ItineraryId == session.ItineraryId
        || (summary.SchedulingRequestId is { } requestId && requestId == session.SchedulingRequestId);

    private sealed record OpenSession(long SessionId, long ItineraryId, long? SchedulingRequestId);

    private sealed record TripDayRow(
        long ItineraryId,
        long RequestId,
        long TripId,
        int DayNo,
        DateOnly StartDate,
        string TimeZoneId,
        string Status,
        DateTimeOffset? ValidFrom,
        DateTimeOffset? ValidTo,
        int StopCount,
        decimal EstimatedCost,
        DateTimeOffset StartAt,
        int AvailableMinutes);

    /// <summary>What the plan of a single itinerary costs and when it should have ended.</summary>
    private sealed record PlanFacts(
        long ItineraryId,
        decimal EstimatedCost,
        DateTimeOffset? StartAt,
        int AvailableMinutes,
        DateTimeOffset? ValidTo)
    {
        public int? LateMinutes => StartAt is { } start
            ? ItineraryOverflowDto.LateMinutesOf(ValidTo, start.AddMinutes(AvailableMinutes))
            : null;
    }

    private sealed record GroupedTrip(
        long[] HiddenItineraryIds,
        string Status,
        DateTimeOffset? ValidFrom,
        DateTimeOffset? ValidTo,
        int StopCount,
        decimal EstimatedCost,
        int LateMinutes);
}