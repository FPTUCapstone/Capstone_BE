using FluentAssertions;

using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Weighted;

/// <summary>
/// UC-10 phase 2 (A1, AC-A1.1): the three paces on a three-day trip planned by the real <c>TripPlanner</c>, 8 hours a day
/// (the only day length with D2 targets). The full report (five personas, 8 and 12 hours) comes from
/// <c>tools/benchmarks/weighted-gate --trip-pace</c>.
/// </summary>
public sealed class TripPaceEvidenceTests
{
    private static WeightedGateConfiguration Shipped() =>
        WeightedGateConfiguration.LoadShipped(WeightedGateConfiguration.FindRepositoryRoot(AppContext.BaseDirectory));

    [Fact]
    public async Task EightHourDays_EveryPaceGivesATripWithAFilledDayAndPaceOrderedStops()
    {
        var report = await TripPaceEvidence.RunAsync(Shipped(), hoursPerDay: 8, days: 3, personas: ["DefaultGeneralist"]);

        report.Failures.Should().BeEmpty();
        report.Rows.Should().HaveCount(9, "three paces over three days");
        report.Rows.Should().OnlyContain(row => row.Stops > 0, "no day is empty while candidates remain");
        report.MeanStops(TravelerPace.Relaxed).Should().BeLessThanOrEqualTo(report.MeanStops(TravelerPace.Moderate));
        report.MeanStops(TravelerPace.Moderate).Should().BeLessThanOrEqualTo(report.MeanStops(TravelerPace.Fast));
    }

    /// <summary>
    /// The shipped configuration is off the D2 range for Moderate and Fast (docs/benchmarks/UC-10-pace-check-*): the
    /// per-day diversity caps (one or two places per group) stop a day before its pace does. This pins that cause: with the
    /// caps lifted the same trip lands inside D2 for Relaxed and Moderate, so the harness and the pace parameters agree.
    /// What to do about the caps is a decision for the project owner, not for this test.
    /// </summary>
    [Fact]
    public async Task EightHourDays_WithTheDiversityCapsLifted_RelaxedAndModerateAreInsideTheD2Range()
    {
        var root = WeightedGateConfiguration.FindRepositoryRoot(AppContext.BaseDirectory);
        var lifted = new Dictionary<string, string?>
        {
            ["SchedulingGeneration:DiversityCaps:DefaultLoved"] = "8",
            ["SchedulingGeneration:DiversityCaps:DefaultOther"] = "8",
        };
        foreach (var group in new[] { "Heritage", "Beach", "Relaxation", "Culture & Museum" })
        {
            lifted[$"SchedulingGeneration:DiversityCaps:GroupOverrides:{group}:Loved"] = "8";
            lifted[$"SchedulingGeneration:DiversityCaps:GroupOverrides:{group}:Other"] = "8";
        }

        var report = await TripPaceEvidence.RunAsync(
            WeightedGateConfiguration.LoadShipped(root, lifted),
            hoursPerDay: 8,
            days: 3,
            personas: ["DefaultGeneralist"]);

        report.Failures.Should().BeEmpty();
        foreach (var row in report.Rows.Where(row => row.Pace != TravelerPace.Fast))
        {
            TripPaceEvidenceReport.WithinD2(row).Should().BeTrue(
                "{0} day {1} of the {2} pace has {3} stops", row.PersonaId, row.DayNo, row.Pace, row.Stops);
        }
    }
}