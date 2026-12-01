using FluentAssertions;

using TripMate.Application.Features.Routes;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Routes;

public class RouteConcurrencyTokenTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
    private static readonly PoiCategory Category = PoiCategory.Create("Attraction", null);

    private static PointOfInterest Poi(long id)
    {
        var poi = PointOfInterest.Create(Category, $"Poi {id}", 16m + id / 100m, 108m, 1, Now);
        poi.Id = id;
        return poi;
    }

    private static RouteSegment Route() =>
        RouteSegment.Create(Poi(1), Poi(2), 2.5m, 10, TransportMode.Car, "Note", 1, Guid.NewGuid(), Now);

    [Fact]
    public void Token_IsStableForSameValues()
    {
        var route = Route();

        RouteConcurrencyToken.Compute(route).Should().Be(RouteConcurrencyToken.Compute(route))
            .And.MatchRegex("^[0-9A-F]{64}$");
    }

    public static TheoryData<string, Action<RouteSegment>> Mutations => new()
    {
        { "endpoint", route => route.Update(Poi(3), Poi(2), 2.5m, 10, TransportMode.Car, "Note") },
        { "distance", route => route.Update(Poi(1), Poi(2), 2.6m, 10, TransportMode.Car, "Note") },
        { "duration", route => route.Update(Poi(1), Poi(2), 2.5m, 11, TransportMode.Car, "Note") },
        { "mode", route => route.Update(Poi(1), Poi(2), 2.5m, 10, TransportMode.Walking, "Note") },
        { "note", route => route.Update(Poi(1), Poi(2), 2.5m, 10, TransportMode.Car, "Other") },
        { "status", route => route.Deactivate() },
        { "review flag", route => route.DeactivateForEndpointReview(Now, "Reason") },
    };

    [Theory]
    [MemberData(nameof(Mutations))]
    public void Token_ChangesWhenAnyEditableFieldStatusOrFlagChanges(string _, Action<RouteSegment> mutate)
    {
        var route = Route();
        var before = RouteConcurrencyToken.Compute(route);

        mutate(route);

        RouteConcurrencyToken.Compute(route).Should().NotBe(before);
    }
}
