using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// The places the traveler chose come before the places the system suggests. A suggested rest place on the way costs
/// ten minutes more than a free rest, so it must never be the reason the chosen places do not fit.
/// </summary>
public sealed class ItineraryGenerationServiceSuggestedRestTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    /// <summary>
    /// 90 minutes between two chosen places, 45 from a chosen place to the rest place, 5 to the start and the end:
    /// three places of two hours need 625 minutes with a free rest and 635 with the rest place.
    /// </summary>
    [Fact]
    public async Task ChosenPlacesThatFitOnlyWithAFreeRest_AreNotRefusedBecauseOfARestPlace()
    {
        var result = await new ItineraryGenerationService(new Roads(), new SchedulingGenerationOptions())
            .GenerateAsync(Trip(630));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Where(item => item.Kind == ItineraryItemKind.Visit).Select(item => item.PointOfInterestId)
            .Should().BeEquivalentTo(new long?[] { 1, 2, 3 });
        result.Value.Items.Should().ContainSingle(item => item.Kind == ItineraryItemKind.Rest)
            .Which.PointOfInterestId.Should().BeNull();
    }

    [Fact]
    public async Task ChosenPlacesThatDoNotFitAtAll_AreStillRefused()
    {
        var result = await new ItineraryGenerationService(new Roads(), new SchedulingGenerationOptions())
            .GenerateAsync(Trip(600));

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be("planning.constraints_infeasible");
    }

    [Fact]
    public async Task WhenTheRestPlaceFits_ItIsStillUsed()
    {
        var result = await new ItineraryGenerationService(new Roads(), new SchedulingGenerationOptions())
            .GenerateAsync(Trip(700));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Items.Should().Contain(item => item.Kind == ItineraryItemKind.Rest && item.PointOfInterestId == 99);
    }

    [Fact]
    public async Task TheRetryUsesTheMatrixItAlreadyHas()
    {
        var roads = new Roads();

        await new ItineraryGenerationService(roads, new SchedulingGenerationOptions()).GenerateAsync(Trip(630));

        roads.Requests.Should().Be(1);
    }

    private static GenerationInput Trip(int availableMinutes)
    {
        GenerationCandidate[] places =
        [
            Poi(1, 120, "Museum"), Poi(2, 120, "Museum"), Poi(3, 120, "Museum"), Poi(99, 30, "Rest area"),
        ];
        return new GenerationInput(
            new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.FromHours(7)).ToUniversalTime(),
            Vietnam,
            new RoutePoint(16m, 108m),
            new RoutePoint(16m, 108m),
            availableMinutes,
            TransportMode.Motorbike,
            RestPreference.Auto,
            null,
            places,
            [1, 2, 3]);
    }

    private static GenerationCandidate Poi(long id, int visitMinutes, string category) =>
        new(id, $"Place {id}", new RoutePoint(16m + (id / 100m), 108m, id), visitMinutes, 60_000m,
            [new GenerationOpeningHours(2, new TimeOnly(0, 0), new TimeOnly(23, 59))], CategoryName: category);

    private sealed class Roads : IRouteDurationProvider
    {
        public int Requests { get; private set; }

        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode transportMode, CancellationToken cancellationToken)
        {
            Requests++;
            var durations = new int[points.Count, points.Count];
            for (var from = 0; from < points.Count; from++)
            {
                for (var to = 0; to < points.Count; to++)
                {
                    durations[from, to] = points[from] == points[to] ? 0
                        : points[from].PoiId is null || points[to].PoiId is null ? 5
                        : points[from].PoiId == 99 || points[to].PoiId == 99 ? 45
                        : 90;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations));
        }
    }
}