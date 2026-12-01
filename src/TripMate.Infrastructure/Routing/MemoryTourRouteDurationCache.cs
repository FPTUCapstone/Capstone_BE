using Microsoft.Extensions.Caching.Memory;

using TripMate.Application.Features.Operator.Tours.Common;

namespace TripMate.Infrastructure.Routing;

/// <summary>
/// Bounded process-local memory cache for tour travel-time fallback lookups (15-minute TTL,
/// max 10,000 directed POI-coordinate-mode entries).
/// </summary>
public sealed class MemoryTourRouteDurationCache : ITourRouteDurationCache, IDisposable
{
    private const long MaxEntries = 10_000;
    private static readonly TimeSpan EntryTtl = TimeSpan.FromMinutes(15);

    private readonly MemoryCache _cache = new(new MemoryCacheOptions
    {
        SizeLimit = MaxEntries,
    });

    public bool TryGet(TourRouteDurationCacheKey key, out CachedTourRouteDuration value) =>
        _cache.TryGetValue(BuildCacheKey(key), out value);

    public void Set(TourRouteDurationCacheKey key, CachedTourRouteDuration value)
    {
        using var entry = _cache.CreateEntry(BuildCacheKey(key));
        entry.AbsoluteExpirationRelativeToNow = EntryTtl;
        entry.Size = 1;
        entry.Value = value;
    }

    public void Dispose() => _cache.Dispose();

    private static string BuildCacheKey(TourRouteDurationCacheKey key) =>
        FormattableString.Invariant(
            $"tour-route:{key.TransportMode}:{key.FromPoiId}:{key.FromLatitude:F6},{key.FromLongitude:F6}->{key.ToPoiId}:{key.ToLatitude:F6},{key.ToLongitude:F6}");
}
