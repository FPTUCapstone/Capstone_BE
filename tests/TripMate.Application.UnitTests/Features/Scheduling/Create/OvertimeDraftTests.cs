using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Create;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Create;

public sealed class OvertimeDraftTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    [Fact]
    public async Task TryPlanAsync_PreservesPrimaryExplorationPoi_WhenDroppingSecondaryPlacesFitsBeforeMidnight()
    {
        // Window starts at 08:00 (959m until 23:59).
        // Primary POI 7 (300m) + 3 far places (240m each, 60m legs): all 4 exceed midnight,
        // dropping Primary 7 alone would end earliest, but Primary 7 must be kept by dropping a secondary POI instead.
        var primary = Poi(7, 300);
        var input = new GenerationInput(
            Local(8, 0),
            Vietnam,
            new RoutePoint(16m, 108m),
            new RoutePoint(16m, 108m),
            AvailableMinutes: 540,
            TransportMode.Motorbike,
            RestPreference.Auto,
            BudgetVnd: null,
            Candidates: [primary, Poi(1, 240), Poi(2, 240), Poi(3, 240)],
            MandatoryPoiIds: [7, 1, 2, 3],
            PrimaryPoiId: 7);

        var outcome = await OvertimeDraft.TryPlanAsync(
            input,
            new FixedRoads(60),
            new SchedulingGenerationOptions(),
            CancellationToken.None);

        outcome.Should().NotBeNull();
        outcome!.UnplacedPoiIds.Should().NotContain(7);
        outcome.Plan.Items.Select(item => item.PointOfInterestId).Should().Contain(7);
    }

    [Fact]
    public async Task TryPlanAsync_FallsBackToDroppingPrimary_WhenPrimaryAloneCannotFitBeforeMidnight()
    {
        // Starting at 19:00 leaves 299m until 23:59; Primary 7 needs 300m (cannot fit even alone),
        // while POI 1 (60m) fits cleanly.
        var input = new GenerationInput(
            Local(19, 0),
            Vietnam,
            new RoutePoint(16m, 108m),
            new RoutePoint(16m, 108m),
            AvailableMinutes: 120,
            TransportMode.Motorbike,
            RestPreference.Auto,
            BudgetVnd: null,
            Candidates: [Poi(7, 300), Poi(1, 60)],
            MandatoryPoiIds: [7, 1],
            PrimaryPoiId: 7);

        var outcome = await OvertimeDraft.TryPlanAsync(
            input,
            new FixedRoads(10),
            new SchedulingGenerationOptions(),
            CancellationToken.None);

        outcome.Should().NotBeNull();
        outcome!.UnplacedPoiIds.Should().Equal(7);
        outcome.Plan.Items.Select(item => item.PointOfInterestId).Should().Contain(1);
    }

    private static DateTimeOffset Local(int hour, int minute) =>
        new DateTimeOffset(2026, 11, 10, hour, minute, 0, TimeSpan.FromHours(7)).ToUniversalTime();

    private static GenerationCandidate Poi(long id, int visitMinutes) =>
        new(
            id,
            $"POI {id}",
            new RoutePoint(16m + (id / 100m), 108m, id),
            visitMinutes,
            EstimatedVisitCost: 0m,
            OpeningHours: [new GenerationOpeningHours(2, new TimeOnly(0, 0), new TimeOnly(23, 59))],
            CategoryName: "Theme Park");

    private sealed class FixedRoads(int legMinutes) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken)
        {
            var durations = new int[points.Count, points.Count];
            var unreachable = new bool[points.Count, points.Count];
            for (var from = 0; from < points.Count; from++)
            {
                for (var to = 0; to < points.Count; to++)
                {
                    if (points[from] != points[to])
                    {
                        durations[from, to] = legMinutes;
                    }
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations, unreachable));
        }
    }
}
