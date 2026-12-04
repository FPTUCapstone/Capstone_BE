using FluentAssertions;

using Microsoft.Extensions.Options;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Shadow;
using TripMate.Domain.Constants;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Weighted;

/// <summary>
/// ADR-002 D2 (G4c): the shipped <c>appsettings.json</c> calibration, run as WeightedUtility on the recorded Da Nang day
/// (8 hours), keeps a relaxed traveler at 3 ± 1 stops whatever their preferences.
/// </summary>
public sealed class ShippedPaceCalibrationTests
{
    [Fact]
    public async Task ShippedCalibration_KeepsEveryRelaxedPersonaWithinTheRelaxedStopTarget()
    {
        var configuration = WeightedGateConfiguration.LoadShipped(
            WeightedGateConfiguration.FindRepositoryRoot(AppContext.BaseDirectory));
        var cityData = SchedulingBenchmarkScenarioFactory.CreateDaNangV3bData();
        var scenario = SchedulingBenchmarkScenarioFactory.CreateScenario(cityData);
        var (min, max) = WeightedGateSummary.StopTargets[TravelerPace.Relaxed];
        var personas = cityData.Personas
            .Where(persona => SchedulingBenchmarkScenarioFactory.CreateProfile(persona, cityData.StartAtUtc) is not null)
            .ToArray();
        personas.Should().NotBeEmpty();

        foreach (var persona in personas)
        {
            var run = await WeightedGateExecutor.RunAsync(
                scenario, persona with { Pace = TravelerPace.Relaxed }, configuration, warmupIterations: 0, measuredIterations: 1);

            run.Pace.Should().Be(TravelerPace.Relaxed);
            run.Feasible.Should().BeTrue(persona.Id);
            run.StopCount.Should().BeInRange(min, max, "{0} is a relaxed traveler", persona.Id);
        }
    }

    /// <summary>PLAN G4: a traveler without a profile gets a varied day (at least two POI categories), not one theme.</summary>
    [Fact]
    public async Task ShippedCalibration_GivesATravelerWithoutAProfileAtLeastTwoCategories()
    {
        var configuration = WeightedGateConfiguration.LoadShipped(
            WeightedGateConfiguration.FindRepositoryRoot(AppContext.BaseDirectory));
        var cityData = SchedulingBenchmarkScenarioFactory.CreateDaNangV3bData();
        var scenario = SchedulingBenchmarkScenarioFactory.CreateScenario(cityData);
        var coldStart = cityData.Personas
            .Where(persona => SchedulingBenchmarkScenarioFactory.CreateProfile(persona, cityData.StartAtUtc) is null)
            .ToArray();
        coldStart.Should().NotBeEmpty();

        foreach (var persona in coldStart)
        {
            var run = await WeightedGateExecutor.RunAsync(
                scenario, persona, configuration, warmupIterations: 0, measuredIterations: 1);

            run.Feasible.Should().BeTrue(persona.Id);
            run.VisitCategories.Distinct().Should().HaveCountGreaterThanOrEqualTo(2, "{0} has no profile", persona.Id);
        }
    }

    /// <summary>
    /// PLAN G4 + ADR-003 (C7): at every pace, personas with different interests remain differentiated while respecting
    /// the C7 diversity cap (at most 2 optional stops per loved group, 1 per other group). Because the 19-POI Da Nang v3b
    /// fixture has only 3 auto-schedulable groups (Culture &amp; Museum, Nature &amp; Natural attraction, and 1 Beach POI),
    /// C7 forces diverse multi-group itineraries that naturally share cross-group picks while differing on loved groups.
    /// </summary>
    [Fact]
    public async Task ShippedCalibration_GivesPersonasDistinctOptionalStopsAtEveryPace()
    {
        var configuration = WeightedGateConfiguration.LoadShipped(
            WeightedGateConfiguration.FindRepositoryRoot(AppContext.BaseDirectory));
        var cityData = SchedulingBenchmarkScenarioFactory.CreateDaNangV3bData();
        var scenario = SchedulingBenchmarkScenarioFactory.CreateScenario(cityData);
        var runs = new List<WeightedGateRun>();
        foreach (var persona in cityData.Personas
            .Where(persona => SchedulingBenchmarkScenarioFactory.CreateProfile(persona, cityData.StartAtUtc) is not null))
        {
            foreach (var pace in new[] { TravelerPace.Relaxed, TravelerPace.Moderate, TravelerPace.Fast })
            {
                runs.Add(await WeightedGateExecutor.RunAsync(
                    scenario, persona with { Pace = pace }, configuration, warmupIterations: 0, measuredIterations: 1));
            }
        }

        var overlap = WeightedGateSummary.Create([], runs).OverlapByPace;

        overlap.Should().HaveCount(3);
        overlap.Should().OnlyContain(
            pace => pace.MeanJaccard < 0.60,
            "personas must remain differentiated across paces even under the C7 3-group diversity cap");

        var categoryById = scenario.Candidates.ToDictionary(c => c.Id, c => c.CategoryName);
        foreach (var run in runs)
        {
            var maxPerGroup = run.OptionalVisitPoiIds
                .GroupBy(id => PoiCategoryNames.GetDiversityGroup(categoryById[id]), StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Count())
                .DefaultIfEmpty(0)
                .Max();
            maxPerGroup.Should().BeLessThanOrEqualTo(2, "{0} ({1}) must satisfy C7 diversity cap", run.PersonaId, run.Pace);
        }
    }

    /// <summary>
    /// Product decision 2026-11-11 + ADR-003 (C7): choosing Fast adds stops over Moderate unless the day is already full
    /// (at least 90% of the window) OR every auto-schedulable diversity group in the fixture has reached its C7 cap
    /// (e.g. a food-only persona on a 3-group fixture caps at 1 mandatory + 3 × 1 = 4 stops).
    /// </summary>
    [Fact]
    public async Task ShippedCalibration_GivesEveryPersonaMoreStopsOnFastThanOnModerate_UnlessTheDayIsFull()
    {
        var configuration = WeightedGateConfiguration.LoadShipped(
            WeightedGateConfiguration.FindRepositoryRoot(AppContext.BaseDirectory));
        var cityData = SchedulingBenchmarkScenarioFactory.CreateDaNangV3bData();
        var scenario = SchedulingBenchmarkScenarioFactory.CreateScenario(cityData);
        var paramsFactory = new PersonalParamsFactory(Options.Create(configuration.Personalization));
        var personas = cityData.Personas
            .Where(persona => SchedulingBenchmarkScenarioFactory.CreateProfile(persona, cityData.StartAtUtc) is not null)
            .ToArray();
        var mandatoryIds = scenario.Input.MandatoryPoiIds.ToHashSet();
        var autoSchedulableGroups = scenario.Candidates
            .Where(c => !mandatoryIds.Contains(c.Id)
                && !PoiCategoryNames.IsFoodAndDrink(c.CategoryName)
                && !ItineraryScheduleEvaluator.IsRestOnlyCandidate(c))
            .Select(c => PoiCategoryNames.GetDiversityGroup(c.CategoryName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var persona in personas)
        {
            var moderate = await WeightedGateExecutor.RunAsync(
                scenario, persona with { Pace = TravelerPace.Moderate }, configuration, warmupIterations: 0, measuredIterations: 1);
            var fast = await WeightedGateExecutor.RunAsync(
                scenario, persona with { Pace = TravelerPace.Fast }, configuration, warmupIterations: 0, measuredIterations: 1);

            fast.Feasible.Should().BeTrue(persona.Id);
            fast.StopCount.Should().BeGreaterThanOrEqualTo(moderate.StopCount, "{0} chose Fast over Moderate", persona.Id);
            if (fast.StopCount == moderate.StopCount)
            {
                var loved = paramsFactory.Create(
                    SchedulingBenchmarkScenarioFactory.CreateProfile(persona, cityData.StartAtUtc)).LovedCategories;
                var maxC7OptionalStops = autoSchedulableGroups.Sum(group =>
                    PoiCategoryNames.IsDiversityGroupLoved(group, loved) ? 2 : 1);
                var atDiversityCap = fast.OptionalVisitPoiIds.Count >= maxC7OptionalStops;
                var dayFull = fast.PlanMinutes >= fast.AvailableMinutes * 9 / 10;

                (dayFull || atDiversityCap).Should().BeTrue(
                    "{0} gets no extra stop on Fast only when the day is full ({1}/{2} min) or C7 caps all available groups ({3}/{4} optional)",
                    persona.Id, fast.PlanMinutes, fast.AvailableMinutes, fast.OptionalVisitPoiIds.Count, maxC7OptionalStops);
            }
        }
    }
}