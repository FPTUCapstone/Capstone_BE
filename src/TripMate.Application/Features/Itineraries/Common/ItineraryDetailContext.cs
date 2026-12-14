using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Trips.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Itineraries.Common;

/// <summary>The scheduling request and its end POI, which give an itinerary detail its trip-level fields.</summary>
public sealed record ItineraryDetailContext(
    SchedulingRequest? Request,
    PointOfInterest? EndPoi,
    ItineraryLocationDto? TripReturn = null)
{
    public static async Task<ItineraryDetailContext> LoadAsync(
        IApplicationDbContext dbContext,
        long? schedulingRequestId,
        CancellationToken cancellationToken)
    {
        if (schedulingRequestId is null)
        {
            return new ItineraryDetailContext(null, null);
        }

        var request = await dbContext.SchedulingRequests
            .AsNoTracking()
            .Include(item => item.Trip)
            .SingleOrDefaultAsync(item => item.Id == schedulingRequestId.Value, cancellationToken);
        var endPoi = request?.EndPointOfInterestId is { } endPoiId
            ? await dbContext.PointsOfInterest
                .AsNoTracking()
                .SingleOrDefaultAsync(poi => poi.Id == endPoiId, cancellationToken)
            : null;
        ItineraryLocationDto? tripReturn = null;
        if (request is { TripId: not null, EndPointOfInterestId: null })
        {
            var end = await TripDayEnd.ResolveAsync(dbContext, request, cancellationToken);
            tripReturn = new ItineraryLocationDto(end.Point.Latitude, end.Point.Longitude, end.Address, end.Name);
        }

        return new ItineraryDetailContext(request, endPoi, tripReturn);
    }
}