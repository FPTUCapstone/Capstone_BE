using FluentAssertions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

public sealed class DiningRestTests
{
    // 2026-12-17 (itinerary 1811): a meal or drink the traveler adds right after the rest point is the rest,
    // however far it is, however long the stay, sheltered or not; the free 30 minutes are dropped, not added.
    [Theory]
    [InlineData(5, 45, true)]
    [InlineData(26, 58, true)]
    [InlineData(26, 20, true)]
    [InlineData(26, 58, false)]
    public async Task FixedOrder_NextMealReplacesTheAutomaticRest(int legMinutes, int mealMinutes, bool sheltered)
    {
        var (input, matrix) = Scenario(legMinutes, mealMinutes, sheltered);
        var result = await Generate(input, matrix, [12, 31]);
        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().NotContain(item => item.Kind == ItineraryItemKind.Rest);
        var museum = result.Value.Items.Single(item => item.PointOfInterestId == 12);
        var meal = result.Value.Items.Single(item => item.PointOfInterestId == 31);
        meal.PlannedArrivalUtc.Should().Be(museum.PlannedDepartureUtc.AddMinutes(legMinutes + 10));
        (meal.PlannedDepartureUtc - meal.PlannedArrivalUtc).TotalMinutes.Should().Be(mealMinutes);
        result.Value.TotalEstimatedCost.Should().Be(210_000m);
    }

    [Theory]
    [InlineData(RestPreference.Auto, 0)]
    // The museum after the meal is the last visit: the traveler goes back instead of resting (QA 2026-12-18).
    [InlineData(RestPreference.Frequent, 0)]
    [InlineData(RestPreference.None, 0)]
    public async Task Meal_ResetsContinuousActivity_AndSatisfiesAutoRest(RestPreference preference, int expectedRests)
    {
        var (input, matrix) = Scenario(5, 45, true);
        input = input with
        {
            RestPreference = preference,
            AvailableMinutes = 600,
            Candidates = input.Candidates.Append(Poi(44, "Museum", 150, true)).ToArray()
        };
        matrix = RouteDurationMatrix.Create(new int[,] {
            {0,5,5,5,5}, {5,0,5,5,5}, {5,5,0,5,5}, {5,5,5,0,5}, {5,5,5,5,0} });
        var result = await Generate(input, matrix, [12, 31, 44]);
        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Count(item => item.Kind == ItineraryItemKind.Rest).Should().Be(expectedRests);
        result.Value.Items.Single(item => item.PointOfInterestId == 44).PlannedArrivalUtc
            .Should().Be(result.Value.Items.Single(item => item.PointOfInterestId == 31).PlannedDepartureUtc.AddMinutes(15));
    }

    [Fact]
    public async Task Meal_ClosedOnArrival_DoesNotRemoveRest()
    {
        var (input, matrix) = Scenario(5, 45, true);
        input = input with
        {
            Candidates = input.Candidates.Select(candidate => candidate.Id == 31
            ? candidate with { OpeningHours = [new GenerationOpeningHours(2, new TimeOnly(11, 30), new TimeOnly(23, 59))] }
            : candidate).ToArray()
        };
        var result = await Generate(input, matrix, [12, 31]);
        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().Contain(item => item.Kind == ItineraryItemKind.Rest);
    }

    [Fact]
    public async Task Meal_DoesNotBypassBudgetOrOpeningHours()
    {
        var (input, matrix) = Scenario(5, 45, true);
        (await Generate(input with { BudgetVnd = 200_000m }, matrix, [12, 31])).IsFailure.Should().BeTrue();
        input = input with
        {
            Candidates = input.Candidates.Select(candidate => candidate.Id == 31
            ? candidate with { OpeningHours = [] } : candidate).ToArray()
        };
        (await Generate(input, matrix, [12, 31])).IsFailure.Should().BeTrue();
    }

    [Theory]
    [InlineData("Food & Drink", 10, IndoorOutdoorType.Outdoor, false, true)]
    [InlineData("Food & Drink", 45, IndoorOutdoorType.Outdoor, false, true)]
    [InlineData("Food & Drink", 45, IndoorOutdoorType.Indoor, true, true)]
    [InlineData("Museum", 45, IndoorOutdoorType.Indoor, true, false)]
    public void DiningRest_AnyFoodAndDrinkStopCounts(string category, int duration,
        IndoorOutdoorType environment, bool sheltered, bool qualifies)
    {
        var poi = Poi(31, category, duration, sheltered) with { IndoorOutdoor = environment };
        ItineraryScheduleEvaluator.IsDiningRest(poi).Should().Be(qualifies);
    }

    private static (GenerationInput, RouteDurationMatrix) Scenario(int legMinutes, int mealMinutes, bool sheltered)
    {
        var input = new GenerationInput(new DateTimeOffset(2026, 11, 10, 1, 0, 0, TimeSpan.Zero),
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"), new RoutePoint(16m, 108m), new RoutePoint(16m, 108m),
            480, TransportMode.Motorbike, RestPreference.Auto, 500_000m,
            [Poi(12, "Museum", 150, true), Poi(31, "Food & Drink", mealMinutes, sheltered)], [12]);
        return (input, RouteDurationMatrix.Create(new int[,] {
            {0,5,5,5},{5,0,legMinutes,5},{5,legMinutes,0,5},{5,5,5,0} }));
    }

    private static GenerationCandidate Poi(long id, string category, int duration, bool sheltered) =>
        new(id, category, new RoutePoint(16m, 108m), duration, id == 31 ? 150_000m : 60_000m,
            [new GenerationOpeningHours(2, new TimeOnly(0, 0), new TimeOnly(23, 59))], CategoryName: category, HasShelter: sheltered);

    private static Task<TripMate.Application.Common.Models.Result<GeneratedItineraryPlan>> Generate(
        GenerationInput input, RouteDurationMatrix matrix, long[] order) =>
        new ItineraryGenerationService(new FixedRouting(matrix)).GenerateFixedOrderAsync(input, order, CancellationToken.None);

    private sealed class FixedRouting(RouteDurationMatrix matrix) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(IReadOnlyList<RoutePoint> points, TransportMode mode,
            CancellationToken token) => Task.FromResult(matrix);
    }
}