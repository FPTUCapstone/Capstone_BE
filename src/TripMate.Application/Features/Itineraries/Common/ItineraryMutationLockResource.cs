using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Itineraries.Common;

/// <summary>
/// What a change to an itinerary locks: the series shared by its versions or, for a day of a trip, the whole trip.
/// </summary>
public sealed record ItineraryMutationResource(long Id, long? TripId);

/// <summary>
/// Resolves the stable resource shared by every version of a generated itinerary.
/// </summary>
public static class ItineraryMutationLockResource
{
    public static async Task<Result<ItineraryMutationResource>> ResolveAsync(
        IApplicationDbContext dbContext,
        long itineraryId,
        CancellationToken cancellationToken)
    {
        var resource = await dbContext.Itineraries
            .AsNoTracking()
            .Where(itinerary => itinerary.Id == itineraryId)
            .Select(itinerary => new ItineraryMutationResource(
                itinerary.SchedulingRequestId ?? itinerary.Id,
                itinerary.SchedulingRequest!.TripId))
            .SingleOrDefaultAsync(cancellationToken);

        return resource is null
            ? Result.Failure<ItineraryMutationResource>(ItineraryErrorCodes.NotFound, "The itinerary was not found.")
            : Result.Success(resource);
    }
}