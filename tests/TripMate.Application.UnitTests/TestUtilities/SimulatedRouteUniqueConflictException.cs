namespace TripMate.Application.UnitTests.TestUtilities;

/// <summary>
/// Stands in for the SQL Server unique-index violation (2601/2627) on
/// catalog.RouteSegments' (from_poi_id, to_poi_id, transport_mode) constraint —
/// SqlException cannot be constructed in tests.
/// </summary>
public sealed class SimulatedRouteUniqueConflictException()
    : Exception("Cannot insert duplicate key row in object 'catalog.RouteSegments' with unique index 'UQ_RouteSegments'.");

/// <summary>
/// Stands in for the SQL Server unique-index violation (2601/2627) on
/// catalog.RouteSegments' (created_by, idempotency_key) constraint.
/// </summary>
public sealed class SimulatedRouteSubmissionUniqueConflictException()
    : Exception("Cannot insert duplicate key row in object 'catalog.RouteSegments' with unique index 'UX_RouteSegments_ActorOperation'.");