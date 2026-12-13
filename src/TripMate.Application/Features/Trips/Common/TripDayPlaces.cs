using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Trips.Common;

/// <summary>
/// The places the other days of a trip hold, so a change to one day never takes them
/// (specs/UC-10-multi-day-trips-spec.md, section 5.3). Both lists are empty for a single-day itinerary.
/// </summary>
internal static class TripDayPlaces
{
    /// <summary>
    /// Every place in the current version of another day, with the first day that has it. Rest places count like
    /// visits; a cancelled day is not travelled, so it holds nothing.
    /// </summary>
    public static async Task<IReadOnlyDictionary<long, int>> UsedOnOtherDaysAsync(
        IApplicationDbContext dbContext,
        SchedulingRequest request,
        CancellationToken cancellationToken)
    {
        var used = new Dictionary<long, int>();
        if (request.TripId is not { } tripId)
        {
            return used;
        }

        var versions = await dbContext.Itineraries
            .AsNoTracking()
            .Where(itinerary => itinerary.SchedulingRequest!.TripId == tripId
                && itinerary.SchedulingRequestId != request.Id)
            .Select(itinerary => new
            {
                itinerary.Id,
                itinerary.Version,
                itinerary.Status,
                RequestId = itinerary.SchedulingRequestId,
                itinerary.SchedulingRequest!.DayNo,
            })
            .ToListAsync(cancellationToken);
        var currentDays = versions
            .GroupBy(version => version.RequestId)
            .Select(day => day.OrderByDescending(version => version.Version).ThenByDescending(version => version.Id).First())
            .Where(version => version.Status != Itinerary.CancelledStatus)
            .ToDictionary(version => version.Id, version => version.DayNo!.Value);
        if (currentDays.Count == 0)
        {
            return used;
        }

        var currentIds = currentDays.Keys.ToArray();
        var items = await dbContext.ItineraryItems
            .AsNoTracking()
            .Where(item => currentIds.Contains(item.ItineraryId) && item.PointOfInterestId != null)
            .Select(item => new { item.ItineraryId, PoiId = item.PointOfInterestId!.Value })
            .ToListAsync(cancellationToken);
        foreach (var item in items.OrderBy(item => currentDays[item.ItineraryId]))
        {
            used.TryAdd(item.PoiId, currentDays[item.ItineraryId]);
        }

        return used;
    }

    /// <summary>
    /// What the system must not suggest for this day: the places of the other days and, before the last day, the place
    /// the trip ends at.
    /// </summary>
    public static async Task<IReadOnlySet<long>> ReservedAsync(
        IApplicationDbContext dbContext,
        SchedulingRequest request,
        CancellationToken cancellationToken)
    {
        var reserved = (await UsedOnOtherDaysAsync(dbContext, request, cancellationToken)).Keys.ToHashSet();
        if (request is not { TripId: { } tripId, DayNo: { } dayNo })
        {
            return reserved;
        }

        var dayCount = await dbContext.Trips
            .AsNoTracking()
            .Where(trip => trip.Id == tripId)
            .Select(trip => trip.DayCount)
            .SingleAsync(cancellationToken);
        if (dayNo < dayCount)
        {
            // Only the last day stores the end of the trip; day 1 stores the lodging there.
            var tripEnd = await dbContext.SchedulingRequests
                .AsNoTracking()
                .Where(item => item.TripId == tripId && item.DayNo == dayCount)
                .Select(item => item.EndPointOfInterestId)
                .SingleOrDefaultAsync(cancellationToken);
            if (tripEnd is { } endPoiId)
            {
                reserved.Add(endPoiId);
            }
        }

        return reserved;
    }
}