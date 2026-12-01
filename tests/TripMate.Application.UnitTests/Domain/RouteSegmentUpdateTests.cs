using FluentAssertions;

using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Domain;

public class RouteSegmentUpdateTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
    private static readonly PoiCategory Category = PoiCategory.Create("Attraction", null);

    private static PointOfInterest Poi(long id, bool active = true)
    {
        var poi = PointOfInterest.Create(Category, $"Poi {id}", 16m + id / 100m, 108m, 1, Now);
        poi.Id = id;
        if (!active) poi.TryDeactivate(Now);
        return poi;
    }

    private static RouteSegment Route(PointOfInterest from, PointOfInterest to) =>
        RouteSegment.Create(from, to, 2.5m, 10, TransportMode.Car, null, 1, Guid.NewGuid(), Now);

    [Fact]
    public void Update_ReplacesFieldsAndTrimsNote()
    {
        PointOfInterest a = Poi(1), b = Poi(2), c = Poi(3);
        var route = Route(a, b);

        route.Update(a, c, 4.25m, 18, TransportMode.Walking, "  Via the bridge  ");

        route.FromPoiId.Should().Be(1);
        route.ToPoiId.Should().Be(3);
        route.DistanceKm.Should().Be(4.25m);
        route.EstimatedDurationMinutes.Should().Be(18);
        route.TransportMode.Should().Be(TransportMode.Walking);
        route.RouteNote.Should().Be("Via the bridge");
        route.Status.Should().Be(RouteStatus.Active);
    }

    [Fact]
    public void Update_ChangedEndpointMustBeActive()
    {
        PointOfInterest a = Poi(1), b = Poi(2), inactive = Poi(3, active: false);
        var route = Route(a, b);

        var act = () => route.Update(a, inactive, 2.5m, 10, TransportMode.Car, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Update_OriginEqualToDestinationThrows()
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);

        var act = () => route.Update(b, b, 2.5m, 10, TransportMode.Car, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Update_ActiveRouteRejectsUnchangedInactiveEndpoint()
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);
        b.TryDeactivate(Now);

        var act = () => route.Update(a, b, 3m, 12, TransportMode.Car, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Update_InactiveRouteKeepsUnchangedInactiveEndpointAndKeepsFlag()
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);
        b.TryDeactivate(Now);
        route.DeactivateForEndpointReview(Now, "Endpoint deactivated.");

        route.Update(a, b, 3m, 12, TransportMode.Car, "Corrected");

        route.DistanceKm.Should().Be(3m);
        route.RouteNote.Should().Be("Corrected");
        route.Status.Should().Be(RouteStatus.Inactive);
        route.RequiresReview.Should().BeTrue();
        route.ReviewFlagReason.Should().Be("Endpoint deactivated.");
    }

    [Fact]
    public void Update_ClearsReviewFlagWhenBothEndpointsActive()
    {
        PointOfInterest a = Poi(1), b = Poi(2), replacement = Poi(3);
        var route = Route(a, b);
        b.TryDeactivate(Now);
        route.DeactivateForEndpointReview(Now, null);

        route.Update(a, replacement, 2.5m, 10, TransportMode.Car, null);

        route.RequiresReview.Should().BeFalse();
        route.ReviewFlaggedAtUtc.Should().BeNull();
        route.ReviewFlagReason.Should().BeNull();
        route.Status.Should().Be(RouteStatus.Inactive);
    }

    [Theory]
    [InlineData(10000.00)]
    [InlineData(1.234)]
    [InlineData(0)]
    public void Update_RejectsDistanceAbove9999_99OrThreeDecimalsOrNonPositive(double distance)
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);

        var act = () => route.Update(a, b, (decimal)distance, 10, TransportMode.Car, null);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Update_RejectsNonPositiveDuration()
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);

        var act = () => route.Update(a, b, 2.5m, 0, TransportMode.Car, null);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Deactivate_SetsInactiveAndLeavesFlagUntouched()
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);

        route.Deactivate();

        route.Status.Should().Be(RouteStatus.Inactive);
        route.RequiresReview.Should().BeFalse();
    }

    [Fact]
    public void Deactivate_WhenInactiveThrowsInvalidOperation()
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);
        route.Deactivate();

        var act = () => route.Deactivate();

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Activate_RequiresBothEndpointsActiveAndClearsFlag()
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);
        route.DeactivateForEndpointReview(Now, null);

        route.Activate();

        route.Status.Should().Be(RouteStatus.Active);
        route.RequiresReview.Should().BeFalse();
        route.ReviewFlaggedAtUtc.Should().BeNull();
        route.ReviewFlagReason.Should().BeNull();
    }

    [Fact]
    public void Activate_WithInactiveEndpointThrows()
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);
        route.Deactivate();
        b.TryDeactivate(Now);

        var act = () => route.Activate();

        act.Should().Throw<ArgumentException>();
        route.Status.Should().Be(RouteStatus.Inactive);
    }

    [Fact]
    public void Activate_WhenActiveThrowsInvalidOperation()
    {
        PointOfInterest a = Poi(1), b = Poi(2);
        var route = Route(a, b);

        var act = () => route.Activate();

        act.Should().Throw<InvalidOperationException>();
    }
}
