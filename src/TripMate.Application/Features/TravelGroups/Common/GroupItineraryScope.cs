using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.TravelGroups.Common;

internal static class GroupItineraryScope
{
    /// <summary>
    /// Whether the group shares this itinerary: the one it was created on, another version of that day, or,
    /// for a group of a multi-day trip, any day of the trip.
    /// </summary>
    public static async Task<bool> CoversAsync(
        IApplicationDbContext dbContext,
        TravelGroup group,
        long itineraryId,
        CancellationToken cancellationToken)
    {
        var scheduleId = await dbContext.Itineraries
            .Where(itinerary => itinerary.Id == group.ItineraryId)
            .Select(itinerary => itinerary.SchedulingRequestId)
            .SingleOrDefaultAsync(cancellationToken);
        var tripId = group.TripId;
        return await dbContext.Itineraries.AnyAsync(
            itinerary => itinerary.Id == itineraryId
                && (itinerary.Id == group.ItineraryId
                    || (scheduleId != null && itinerary.SchedulingRequestId == scheduleId)
                    || (tripId != null && itinerary.SchedulingRequest != null
                        && itinerary.SchedulingRequest.TripId == tripId)),
            cancellationToken);
    }
}