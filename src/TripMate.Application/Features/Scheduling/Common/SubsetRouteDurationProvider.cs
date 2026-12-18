using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Scheduling.Common;

/// <summary>
/// Answers from a matrix that was already fetched, for any of its points in any order, so that many trial runs cost one
/// routing call. Points are matched by value; the matrix belongs to one transport mode, so the mode is not checked.
/// </summary>
public sealed class SubsetRouteDurationProvider(IReadOnlyList<RoutePoint> points, RouteDurationMatrix matrix)
    : IRouteDurationProvider
{
    private readonly IReadOnlyList<RoutePoint> _points = points.Count == matrix.PointCount
        ? points
        : throw new InvalidOperationException("Route provider returned a matrix with an unexpected size.");

    public Task<RouteDurationMatrix> GetMatrixAsync(
        IReadOnlyList<RoutePoint> requested,
        TransportMode transportMode,
        CancellationToken cancellationToken) =>
        Task.FromResult(matrix.Select(requested.Select(IndexOf).ToArray()));

    // Equal points (a start that is also the end) are the same location, so their first index stands for both.
    private int IndexOf(RoutePoint point)
    {
        for (var index = 0; index < _points.Count; index++)
        {
            if (_points[index] == point)
            {
                return index;
            }
        }

        throw new InvalidOperationException("A route point is not part of the fetched matrix.");
    }
}