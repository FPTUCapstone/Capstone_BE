using FluentAssertions;

using Microsoft.Extensions.Configuration;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Csp.Objectives;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling;

/// <summary>
/// UC-10 D3 (2026-12-22): a motorbike or car leg that leaves during a rush hour takes longer. The stored leg keeps the
/// road time; the delay shows in the arrival. Every leg is 20 minutes and 5 km, so the full buffer applies.
/// Tuesday 2026-11-10 and Sunday 2026-11-15 in Vietnam.
/// </summary>
public sealed class RushHourTravelTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private static readonly TrafficOptions Weekdays = new()
    {
        Enabled = true,
        Periods =
        [
            new TrafficPeriod { Days = [1, 2, 3, 4, 5], From = new TimeOnly(7, 0), To = new TimeOnly(8, 30), Factor = 1.25m },
            new TrafficPeriod { Days = [1, 2, 3, 4, 5], From = new TimeOnly(16, 30), To = new TimeOnly(19, 0), Factor = 1.35m },
        ],
    };

    [Theory]
    [InlineData(2026, 11, 10, 7, 30, TransportMode.Motorbike, 1.25)]
    [InlineData(2026, 11, 10, 7, 0, TransportMode.Car, 1.25)]
    [InlineData(2026, 11, 10, 8, 30, TransportMode.Car, 1)] // The end of a period is outside it.
    [InlineData(2026, 11, 10, 17, 0, TransportMode.Car, 1.35)]
    [InlineData(2026, 11, 15, 7, 30, TransportMode.Car, 1)] // Sunday.
    [InlineData(2026, 11, 10, 7, 30, TransportMode.Walking, 1)] // Walking is not slowed by traffic.
    public void Factor_FollowsTheLocalDepartureTime(int year, int month, int day, int hour, int minute, TransportMode mode, double expected)
    {
        var departure = new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.FromHours(7));

        Weekdays.FactorAt(mode, departure, Vietnam).Should().Be((decimal)expected);
    }

    [Fact]
    public void Factor_WhenDisabled_IsOne()
    {
        var disabled = new TrafficOptions { Enabled = false, Periods = Weekdays.Periods };

        disabled.FactorAt(TransportMode.Car, Local(2026, 11, 10, 7, 30), Vietnam).Should().Be(1m);
    }

    [Theory]
    [InlineData(20, 1.25, 25)]
    [InlineData(17, 1.25, 22)] // 21.25 is rounded up.
    [InlineData(0, 1.35, 0)]
    public void RoadMinutes_RoundUp(int raw, double factor, int expected)
    {
        TrafficOptions.Scale(raw, (decimal)factor).Should().Be(expected);
    }

    [Theory]
    [InlineData(2026, 11, 10, "08:05-09:05", 130)] // 07:30 + 25 + 10 buffer; back at 09:05 + 20 + 15.
    [InlineData(2026, 11, 15, "08:00-09:00", 125)]
    public void Evaluate_MorningLeg_TakesLongerOnAWeekday(int year, int month, int day, string visit, int totalMinutes)
    {
        var input = Input(Local(year, month, day, 7, 30), TransportMode.Car);
        var candidates = input.Candidates.ToArray();

        var schedule = new ItineraryScheduleEvaluator(new SchedulingGenerationOptions { Traffic = Weekdays })
            .Evaluate(input, candidates, Matrix(1), candidates, Indices(candidates));

        schedule.Should().NotBeNull();
        Timeline(schedule!.Plan).Should().Equal($"Visit 1 {visit}");
        schedule.TotalDurationMinutes.Should().Be(totalMinutes);
        schedule.TotalMatrixTravelMinutes.Should().Be(40);
        schedule.Plan.InitialLeg!.DurationMinutes.Should().Be(20);
    }

    [Fact]
    public void Evaluate_ReturnInTheEveningRush_EndsLater()
    {
        var input = Input(Local(2026, 11, 10, 15, 0), TransportMode.Motorbike);
        var candidates = input.Candidates.ToArray();

        var schedule = new ItineraryScheduleEvaluator(new SchedulingGenerationOptions { Traffic = Weekdays })
            .Evaluate(input, candidates, Matrix(1), candidates, Indices(candidates));

        // Visit 15:30-16:30, then 27 road minutes and the 15 minute return buffer.
        TimeZoneInfo.ConvertTime(schedule!.EndAtUtc, Vietnam).TimeOfDay.Should().Be(new TimeSpan(17, 12, 0));
    }

    [Theory]
    [InlineData(SchedulingSolverMode.Heuristic)]
    [InlineData(SchedulingSolverMode.Csp)]
    public async Task Generate_RushHourPlan_PassesTheInvariantValidator(SchedulingSolverMode mode)
    {
        var input = Input(Local(2026, 11, 10, 7, 30), TransportMode.Car, places: 2) with { MandatoryPoiIds = [1, 2] };

        var result = await new ItineraryGenerationService(
                new FixedRouting(Matrix(2)),
                new SchedulingGenerationOptions { SolverMode = mode, Traffic = Weekdays })
            .GenerateAsync(input, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        // The first leg leaves at 07:30 (25 road minutes), the second at 09:05, after the rush hour (20).
        Timeline(result.Value).Select(entry => entry[^11..]).Should().Equal("08:05-09:05", "09:35-10:35");
        result.Value.Items.Where(item => item.TravelDurationToNextMinutes is not null)
            .Should().NotBeEmpty().And.OnlyContain(item => item.TravelDurationToNextMinutes == 20);
    }

    [Fact]
    public async Task Generate_WeightedCsp_KeepsTheObjectiveChecks()
    {
        var input = Input(Local(2026, 11, 10, 7, 30), TransportMode.Car, places: 2) with { MandatoryPoiIds = [1] };
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
            Traffic = Weekdays,
        };
        var weighted = new WeightedRequestInputsFactory(new PersonalParamsFactory(), new ConstantTimeFitFactory())
            .Create(input.Candidates, null, input, PoiRankingOutcomeCategory.Success);

        var result = await new ItineraryGenerationService(new FixedRouting(Matrix(2)), options)
            .GenerateAsync(input, weighted, CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.ModelObjective.Should().NotBeNull();
    }

    [Fact]
    public void Bind_ReadsThePeriods()
    {
        var options = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SchedulingGeneration:Traffic:Enabled"] = "true",
                ["SchedulingGeneration:Traffic:Periods:0:Days:0"] = "1",
                ["SchedulingGeneration:Traffic:Periods:0:Days:1"] = "5",
                ["SchedulingGeneration:Traffic:Periods:0:From"] = "07:00",
                ["SchedulingGeneration:Traffic:Periods:0:To"] = "08:30",
                ["SchedulingGeneration:Traffic:Periods:0:Factor"] = "1.25",
            })
            .Build()
            .GetSection(SchedulingGenerationOptions.SectionName)
            .Get<SchedulingGenerationOptions>()!;

        options.Traffic.Enabled.Should().BeTrue();
        options.Traffic.Periods.Should().ContainSingle();
        var period = options.Traffic.Periods[0];
        period.Days.Should().Equal(1, 5);
        period.From.Should().Be(new TimeOnly(7, 0));
        period.To.Should().Be(new TimeOnly(8, 30));
        period.Factor.Should().Be(1.25m);
    }

    [Theory]
    [InlineData(0.9, 7, 8, 1)]
    [InlineData(3.5, 7, 8, 1)]
    [InlineData(1.2, 8, 7, 1)]
    [InlineData(1.2, 7, 8, 7)]
    public void Validator_RejectsABadPeriod(double factor, int fromHour, int toHour, int day)
    {
        var options = new SchedulingGenerationOptions
        {
            Traffic = new TrafficOptions
            {
                Enabled = true,
                Periods = [new TrafficPeriod { Days = [day], From = new TimeOnly(fromHour, 0), To = new TimeOnly(toHour, 0), Factor = (decimal)factor }],
            },
        };

        new SchedulingGenerationOptionsValidator().Validate(null, options).Failed.Should().BeTrue();
    }

    [Fact]
    public void Validator_AcceptsTheShippedPeriods()
    {
        new SchedulingGenerationOptionsValidator()
            .Validate(null, new SchedulingGenerationOptions { Traffic = Weekdays })
            .Succeeded.Should().BeTrue();
    }

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.FromHours(7));

    private static GenerationInput Input(DateTimeOffset start, TransportMode mode, int places = 1) =>
        new(start, Vietnam, new RoutePoint(16m, 108m), new RoutePoint(16m, 108m), 600, mode, RestPreference.None,
            null, Enumerable.Range(1, places).Select(id => Poi(id)).ToArray(), places == 1 ? [1] : []);

    private static GenerationCandidate Poi(long id) =>
        new(id, $"Museum {id}", new RoutePoint(16m + id / 100m, 108m), 60, 0m,
            Enumerable.Range(0, 7)
                .Select(day => new GenerationOpeningHours((byte)day, new TimeOnly(0, 0), new TimeOnly(23, 59)))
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

    private static Dictionary<long, int> Indices(IReadOnlyList<GenerationCandidate> candidates) =>
        candidates.Select((candidate, index) => (candidate.Id, index + 1)).ToDictionary(pair => pair.Id, pair => pair.Item2);

    private static string[] Timeline(GeneratedItineraryPlan plan) =>
        plan.Items.OrderBy(item => item.SequenceNo).Select(item =>
            $"Visit {item.PointOfInterestId} {TimeZoneInfo.ConvertTime(item.PlannedArrivalUtc, Vietnam):HH:mm}-{TimeZoneInfo.ConvertTime(item.PlannedDepartureUtc, Vietnam):HH:mm}")
            .ToArray();

    private sealed class FixedRouting(RouteDurationMatrix matrix) : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode mode, CancellationToken token) => Task.FromResult(matrix);
    }
}