using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Trips.Common;

/// <summary>
/// Where the day a request plans really ends. A request can only store "a place" or "back to where this day starts";
/// the last day of a trip with a lodging and no end place goes back to where the trip started, which is the start of
/// day 1 (specs/UC-10-multi-day-trips-spec.md, section 5.1).
/// </summary>
internal static class TripDayEnd
{
    public static async Task<(RoutePoint Point, string? Name, string? Address)> ResolveAsync(
        IApplicationDbContext dbContext,
        SchedulingRequest request,
        CancellationToken cancellationToken)
    {
        if (request.EndPointOfInterestId is { } endPoiId)
        {
            var poi = await dbContext.PointsOfInterest
                .AsNoTracking()
                .Where(item => item.Id == endPoiId)
                .Select(item => new { item.Latitude, item.Longitude, item.Name, item.Address })
                .SingleOrDefaultAsync(cancellationToken);
            if (poi is not null)
            {
                return (new RoutePoint(poi.Latitude, poi.Longitude, endPoiId), poi.Name, poi.Address);
            }
        }
        else if (request is { TripId: { } tripId, DayNo: { } dayNo })
        {
            var isLastDayFromLodging = await dbContext.Trips
                .AsNoTracking()
                .AnyAsync(
                    trip => trip.Id == tripId && trip.DayCount == dayNo && trip.LodgingPoiId != null,
                    cancellationToken);
            if (isLastDayFromLodging)
            {
                var tripStart = await dbContext.SchedulingRequests
                    .AsNoTracking()
                    .Where(item => item.TripId == tripId && item.DayNo == 1)
                    .Select(item => new { item.StartLatitude, item.StartLongitude, item.StartLocationName })
                    .SingleAsync(cancellationToken);
                return (
                    new RoutePoint(tripStart.StartLatitude, tripStart.StartLongitude),
                    tripStart.StartLocationName,
                    null);
            }
        }

        return (new RoutePoint(request.StartLatitude, request.StartLongitude), request.StartLocationName, null);
    }
}