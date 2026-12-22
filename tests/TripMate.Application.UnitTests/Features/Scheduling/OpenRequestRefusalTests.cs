using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// UC-10 D6 (2026-12-22): when the traveler chose no place and no plan fits, the message says why instead of
/// "Các địa điểm đã chọn không vừa…". Tuesday 2026-11-10 in Vietnam; every leg 20 minutes and 5 km.
/// </summary>
public sealed class OpenRequestRefusalTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task EveryPlaceClosedDuringTheWindow_SaysWhenTheyOpen(SchedulingSolverMode mode)
    {
        var input = Input(Local(20, 0), 180, [Poi(1, open: 8, close: 17), Poi(2, open: 9, close: 16)]);

        var message = await RefusalAsync(input, mode);

        message.Should().Be(
            "Trong khung giờ đã chọn, các địa điểm gần đó đều đã đóng cửa hoặc không đủ thời gian tham quan. "
            + "Hôm đó các địa điểm mở cửa trong khoảng 08:00–17:00.");
    }

    [Fact]
    public async Task EveryPlaceClosedThatDay_AsksForAnotherDay()
    {
        var wednesdayOnly = Poi(1, open: 8, close: 17) with
        {
            OpeningHours = [new GenerationOpeningHours(3, new TimeOnly(8, 0), new TimeOnly(17, 0))],
        };

        var message = await RefusalAsync(Input(Local(8, 0), 480, [wednesdayOnly]));

        message.Should().Be("Các địa điểm gần đó đều đóng cửa vào ngày đã chọn. Hãy chọn ngày khác.");
    }

    [Fact]
    public async Task BudgetBelowTheCheapestTicket_NamesIt()
    {
        var input = Input(Local(8, 0), 480, [Poi(1, cost: 80_000m), Poi(2, cost: 50_000m)]) with { BudgetVnd = 10_000m };

        var message = await RefusalAsync(input);

        message.Should().Be(
            "Ngân sách thấp hơn giá vé rẻ nhất trong khu vực (50.000 đ). Hãy tăng ngân sách hoặc bỏ giới hạn ngân sách.");
    }

    [Fact]
    public async Task BudgetWithoutAnyKnownPrice_SaysSo()
    {
        var input = Input(Local(8, 0), 480, [Poi(1, cost: null), Poi(2, cost: null)]) with { BudgetVnd = 500_000m };

        var message = await RefusalAsync(input);

        message.Should().Be(
            "Các địa điểm gần đó chưa có giá vé nên chưa lập được lịch theo ngân sách. "
            + "Hãy bỏ giới hạn ngân sách hoặc tự chọn địa điểm.");
    }

    [Fact]
    public async Task WindowTooShortForTheNearestPlace_SaysHowLongItNeeds()
    {
        // 20 road + 10 buffer + 60 visit + 20 road + 15 return buffer = 125, rounded up to 135.
        var message = await RefusalAsync(Input(Local(8, 0), 120, [Poi(1, visitMinutes: 60)]));

        message.Should().Be("Khung giờ quá ngắn: cần ít nhất 135 phút cho địa điểm gần nhất, tính cả đường đi.");
    }

    [Fact]
    public async Task ChosenPlaces_KeepTheirMessage()
    {
        var input = Input(Local(8, 0), 120, [Poi(1, visitMinutes: 60)]) with { MandatoryPoiIds = [1] };

        var message = await RefusalAsync(input);

        message.Should().StartWith(SchedulingMessages.ChosenPlacesDoNotFit);
    }

    private static async Task<string?> RefusalAsync(GenerationInput input, SchedulingSolverMode mode = SchedulingSolverMode.Csp)
    {
        var result = await new ItineraryGenerationService(
                new FixedRouting(Matrix(input.Candidates.Count)), new SchedulingGenerationOptions { SolverMode = mode })
            .GenerateAsync(input, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        return result.ErrorMessage;
    }

    private static DateTimeOffset Local(int hour, int minute) => new(2026, 11, 10, hour, minute, 0, TimeSpan.FromHours(7));

    private static GenerationInput Input(DateTimeOffset start, int minutes, IReadOnlyList<GenerationCandidate> places) =>
        new(start, Vietnam, new RoutePoint(16m, 108m), new RoutePoint(16m, 108m), minutes, TransportMode.Motorbike,
            RestPreference.None, null, places, []);

    private static GenerationCandidate Poi(
        long id, int open = 0, int close = 23, decimal? cost = 0m, int visitMinutes = 60) =>
        new(id, $"Museum {id}", new RoutePoint(16m + id / 100m, 108m), visitMinutes, cost,
            Enumerable.Range(0, 7)
                .Select(day => new GenerationOpeningHours(
                    (byte)day, new TimeOnly(open, 0), close == 23 ? new TimeOnly(23, 59) : new TimeOnly(close, 0)))
                .ToArray(),
            CategoryName: "Museum",
            TripMateBaseScore: 0.8m,
            EffectiveDesirabilityScore: 0.8m);

    private static RouteDurationMatrix Matrix(int places)
    {
        var size = places + 2;
        var minutes = new int[size, size];
        var meters = new int[size, size];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                if (row != column)
                {
                    minutes[row, column] = 20;
                    meters[row, column] = 5000;
                }
            }
        }

        return RouteDurationMatrix.Create(minutes, null, meters);
    }

    private sealed class FixedRouting(RouteDurationMatrix matrix) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode mode, CancellationToken token) => Task.FromResult(matrix);
    }
}