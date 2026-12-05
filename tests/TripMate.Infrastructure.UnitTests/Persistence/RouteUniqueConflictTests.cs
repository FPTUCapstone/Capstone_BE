using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using TripMate.Infrastructure.Persistence;
using TripMate.Infrastructure.Persistence.Configurations;

namespace TripMate.Infrastructure.UnitTests.Persistence;

public sealed class RouteUniqueConflictTests
{
    [Theory]
    [InlineData(2601)]
    [InlineData(2627)]
    [InlineData(1205)]
    public void NumberBearingNonSqlException_IsNotRouteUniqueConflict(int number)
    {
        using var context = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().Options);
        var routeTripleException = new DbUpdateException("Save failed", new FakeSqlException(number,
            $"Violation of UNIQUE KEY constraint '{RouteSegmentConfiguration.RouteTripleIndexName}'."));
        var submissionException = new DbUpdateException("Save failed", new FakeSqlException(number,
            $"Violation of UNIQUE KEY constraint '{RouteSegmentConfiguration.ActorOperationIndexName}'."));

        context.IsRouteUniqueConflict(routeTripleException).Should().BeFalse();
        context.IsRouteSubmissionUniqueConflict(submissionException).Should().BeFalse();
    }

    private sealed class FakeSqlException(int number, string message) : Exception(message)
    {
        public int Number { get; } = number;
    }
}