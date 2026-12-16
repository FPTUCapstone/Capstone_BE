namespace TripMate.Application.Common.Interfaces;

/// <summary>
/// Serializes create-group requests that reuse the same traveler idempotency key.
/// The lock lifetime is the surrounding database transaction.
/// </summary>
public interface ITravelGroupCreationLock
{
    Task AcquireAsync(
        long travelerUserId,
        Guid idempotencyKey,
        CancellationToken cancellationToken);

    /// <summary>
    /// Serializes the creations for one multi-day trip, which may have one open group. Take it before any query
    /// that locks a key range, or two creations deadlock.
    /// </summary>
    Task AcquireTripAsync(long tripId, CancellationToken cancellationToken);
}