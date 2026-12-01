using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.Common;

public readonly record struct TourRouteDurationCacheKey(
    long FromPoiId,
    decimal FromLatitude,
    decimal FromLongitude,
    long ToPoiId,
    decimal ToLatitude,
    decimal ToLongitude,
    TransportMode TransportMode);

public readonly record struct CachedTourRouteDuration(
    bool IsReachable,
    int DurationMinutes);

/// <summary>
/// Bounded short-lived cache for non-catalog route duration lookups so repeated GET/preview calls
/// do not hammer external routing providers. Transient provider errors are never cached.
/// </summary>
public interface ITourRouteDurationCache
{
    bool TryGet(TourRouteDurationCacheKey key, out CachedTourRouteDuration value);

    void Set(TourRouteDurationCacheKey key, CachedTourRouteDuration value);
}

public sealed class NullTourRouteDurationCache : ITourRouteDurationCache
{
    public static readonly NullTourRouteDurationCache Instance = new();

    public bool TryGet(TourRouteDurationCacheKey key, out CachedTourRouteDuration value)
    {
        value = default;
        return false;
    }

    public void Set(TourRouteDurationCacheKey key, CachedTourRouteDuration value)
    {
    }
}
