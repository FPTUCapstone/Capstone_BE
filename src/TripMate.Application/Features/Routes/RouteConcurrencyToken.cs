using System.Security.Cryptography;
using System.Text.Json;

using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Routes;

/// <summary>
/// Optimistic-concurrency token for a route (UC-55). RouteSegments has no row-version column,
/// so the token is a SHA-256 over every value a Staff edit can change.
/// </summary>
internal static class RouteConcurrencyToken
{
    public static string Compute(RouteSegment route) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            route.FromPoiId,
            route.ToPoiId,
            route.DistanceKm,
            route.EstimatedDurationMinutes,
            TransportMode = route.TransportMode.ToString(),
            route.RouteNote,
            Status = route.Status.ToString(),
            route.RequiresReview,
        })));
}
