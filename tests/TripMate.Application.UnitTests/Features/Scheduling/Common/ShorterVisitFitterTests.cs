using FluentAssertions;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Csp;
using TripMate.Application.Features.Scheduling.Routing;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Common;

/// <summary>
/// Legs take 5 minutes plus the default buffers, so two 120-minute visits need 290 minutes:
/// 15 + 120 + 15 + 120 + 20 (return).
/// </summary>
public sealed class ShorterVisitFitterTests
{
    [Fact]
    public async Task Fits_ReturnsTheSameDurations()
    {
        var input = Scenario(availableMinutes: 480, visitMinutes: 60);

        var fitted = await Fit(input);

        fitted.Should().BeSameAs(input);
    }

    [Fact]
    public async Task Overflow_ShortensOnlyAsMuchAsNeeded()
    {
        // 20 minutes short. The window is under 300 minutes, so it gets no automatic rest.
        var input = Scenario(availableMinutes: 270, visitMinutes: 120);

        var fitted = await Fit(input);

        fitted.Should().NotBeNull();
        fitted!.Candidates.Sum(candidate => 120 - candidate.VisitDurationMinutes).Should().Be(20);
        fitted.Candidates.Should().OnlyContain(candidate => candidate.VisitDurationMinutes >= 90);
        fitted.Should().BeEquivalentTo(input, options => options
            .Excluding(value => value.Candidates)
            .Excluding(value => value.TimeZone));
    }

    [Fact]
    public async Task Overflow_CountsTheRestTheRealWindowGets()
    {
        // A 360-minute window gets one 30-minute automatic rest: 365 for the visits and legs + 30 is 35 short.
        var input = Scenario(availableMinutes: 360, visitMinutes: 120) with
        {
            Candidates = [Poi(1, 120), Poi(2, 120), Poi(3, 60)],
            MandatoryPoiIds = [1, 2, 3],
        };

        var fitted = await Fit(input);

        fitted.Should().NotBeNull();
        fitted!.Candidates.Sum(candidate => candidate.VisitDurationMinutes).Should().Be(300 - 35);
    }

    /// <summary>
    /// Both places close at 12:25 and the second visit would end at 12:30. Whether or not they open again the next
    /// day, five minutes are missing, not the whole 25%.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingTime_ShortensOnlyWhatIsMissing(bool opensNextDay)
    {
        var tuesday = new GenerationOpeningHours(2, new TimeOnly(0, 0), new TimeOnly(12, 25));
        GenerationOpeningHours[] hours = opensNextDay ? [tuesday, tuesday with { DayOfWeek = 3 }] : [tuesday];
        var input = Scenario(availableMinutes: 480, visitMinutes: 120);
        input = input with
        {
            Candidates = input.Candidates.Select(candidate => candidate with { OpeningHours = hours }).ToArray(),
        };

        var fitted = await Fit(input);

        fitted.Should().NotBeNull();
        fitted!.Candidates.Sum(candidate => 120 - candidate.VisitDurationMinutes).Should().Be(5);
        var plan = await new ItineraryGenerationService(new FiveMinuteLegs()).GenerateAsync(fitted);
        plan.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task OnlyTheMaximumCutFits_ReturnsIt()
    {
        // 60 minutes short, exactly the 2 x 30 that can be taken.
        var fitted = await Fit(Scenario(availableMinutes: 230, visitMinutes: 120));

        fitted.Should().NotBeNull();
        fitted!.Candidates.Select(candidate => candidate.VisitDurationMinutes).Should().Equal(90, 90);
    }

    [Fact]
    public async Task BeyondTwentyFivePercent_ReturnsNull()
    {
        // 90 minutes short, but only 2 x 30 can be taken.
        var fitted = await Fit(Scenario(availableMinutes: 200, visitMinutes: 120));

        fitted.Should().BeNull();
    }

    /// <summary>The production configuration: the weighted CSP refuses to run without its request inputs.</summary>
    [Fact]
    public async Task WeightedUtilityCsp_IsSupported()
    {
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
        };

        var fitted = await Fit(Scenario(availableMinutes: 270, visitMinutes: 120), options);

        fitted.Should().NotBeNull();
        fitted!.Candidates.Sum(candidate => candidate.VisitDurationMinutes).Should().Be(220);
    }

    /// <summary>The cut is found without the CSP, so its time limit cannot change what is shortened.</summary>
    [Fact]
    public async Task CspTimeLimit_DoesNotChangeTheCut()
    {
        var options = new SchedulingGenerationOptions
        {
            SolverMode = SchedulingSolverMode.Csp,
            Csp = new CspOptions { TimeLimitMilliseconds = 0 },
        };

        var fitted = await Fit(Scenario(availableMinutes: 270, visitMinutes: 120), options);

        fitted.Should().NotBeNull();
        fitted!.Candidates.Sum(candidate => candidate.VisitDurationMinutes).Should().Be(220);
    }

    [Fact]
    public void TrialRuns_KeepEveryConfiguredValueButTheSolver()
    {
        var configured = new SchedulingGenerationOptions
        {
            TransitionBufferMinutes = 11,
            FinalReturnBufferMinutes = 12,
            WalkingBufferMinutes = 4,
            CarParkingExtraMinutes = 6,
            Traffic = new TrafficOptions { Enabled = true },
            MaxMatrixCandidates = 13,
            EnableOptionalRouteOptimization = false,
            MaxRouteOptimizationSeeds = 4,
            MaxRouteEvaluations = 200,
            SolverMode = SchedulingSolverMode.Csp,
            MiniRouting = new MiniRoutingOptions(),
            Csp = new CspOptions { Mode = ObjectiveMode.WeightedUtility },
            DiversityCaps = new DiversityCapOptions(),
            FillCorridorKm = 3d,
        };

        var trial = configured.ForTrialRuns();

        trial.SolverMode.Should().Be(SchedulingSolverMode.Heuristic);
        var defaults = new SchedulingGenerationOptions();
        foreach (var property in typeof(SchedulingGenerationOptions).GetProperties()
            .Where(property => property.CanWrite && property.Name != nameof(SchedulingGenerationOptions.SolverMode)))
        {
            // A property added later must be given a value above, so that it cannot be forgotten in the copy.
            property.GetValue(configured).Should().NotBe(property.GetValue(defaults), property.Name);
            property.GetValue(trial).Should().Be(property.GetValue(configured), property.Name);
        }
    }

    [Fact]
    public async Task ShortenChosen_LeavesSuggestedPlacesAsTheyAre()
    {
        var input = Scenario(availableMinutes: 160, visitMinutes: 120) with
        {
            Candidates = [Poi(1, 120), Poi(2, 120)],
            MandatoryPoiIds = [1],
        };

        var shortened = await ShorterVisitFitter.ShortenChosenAsync(
            input, new FiveMinuteLegs(), new SchedulingGenerationOptions(), CancellationToken.None);

        // 15 + 120 + 20 = 155 already fits: nothing changes.
        shortened.Should().BeSameAs(input);

        shortened = await ShorterVisitFitter.ShortenChosenAsync(
            input with { AvailableMinutes = 140 },
            new FiveMinuteLegs(),
            new SchedulingGenerationOptions(),
            CancellationToken.None);

        shortened.Candidates.Select(candidate => candidate.VisitDurationMinutes).Should().Equal(105, 120);
    }

    private static Task<GenerationInput?> Fit(GenerationInput input, SchedulingGenerationOptions? options = null) =>
        ShorterVisitFitter.TryFitAsync(
            input, new FiveMinuteLegs(), options ?? new SchedulingGenerationOptions(), CancellationToken.None);

    private static GenerationInput Scenario(int availableMinutes, int visitMinutes) =>
        new(new DateTimeOffset(2026, 11, 10, 1, 0, 0, TimeSpan.Zero),
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"), new RoutePoint(16m, 108m), new RoutePoint(16m, 108m),
            availableMinutes, TransportMode.Motorbike, RestPreference.Auto, 500_000m,
            [Poi(1, visitMinutes), Poi(2, visitMinutes)], [1, 2]);

    private static GenerationCandidate Poi(long id, int visitMinutes) =>
        new(id, $"Museum {id}", new RoutePoint(16m, 108m, id), visitMinutes, 60_000m,
            [new GenerationOpeningHours(2, new TimeOnly(0, 0), new TimeOnly(23, 59))], CategoryName: "Museum");

    private sealed class FiveMinuteLegs : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points, TransportMode transportMode, CancellationToken cancellationToken)
        {
            var durations = new int[points.Count, points.Count];
            for (var from = 0; from < points.Count; from++)
            {
                for (var to = 0; to < points.Count; to++)
                {
                    durations[from, to] = from == to ? 0 : 5;
                }
            }

            return Task.FromResult(RouteDurationMatrix.Create(durations));
        }
    }
}