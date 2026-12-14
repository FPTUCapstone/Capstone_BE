namespace TripMate.Application.Features.Itineraries.Common;

/// <summary>
/// Serializes owner mutations that create a successor for the same itinerary series.
/// Its lifetime is the surrounding serializable database transaction.
/// </summary>
public interface IItineraryMutationLock
{
    Task AcquireAsync(long mutationResourceId, CancellationToken cancellationToken);

    /// <summary>
    /// One lock for every day of a trip, so two days cannot take the same place and accepting cannot deadlock.
    /// </summary>
    Task AcquireTripAsync(long tripId, CancellationToken cancellationToken);
}

public static class ItineraryMutationLockExtensions
{
    public static Task AcquireForAsync(
        this IItineraryMutationLock mutationLock,
        ItineraryMutationResource resource,
        CancellationToken cancellationToken) =>
        resource.TripId is { } tripId
            ? mutationLock.AcquireTripAsync(tripId, cancellationToken)
            : mutationLock.AcquireAsync(resource.Id, cancellationToken);
}