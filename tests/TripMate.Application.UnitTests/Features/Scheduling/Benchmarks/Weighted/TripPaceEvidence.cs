using System.Globalization;
using System.Text;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Scheduling.Personalization;
using TripMate.Application.Features.Trips.Create;
using TripMate.Application.Features.Trips.Planning;
using TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Shadow;
using TripMate.Application.UnitTests.Features.Trips;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Weighted;

/// <summary>One planned day of a trip run for one persona and pace.</summary>
public sealed record TripPaceDay(
    string PersonaId,
    TravelerPace Pace,
    int DayNo,
    int Stops,
    int TravelMinutes,
    int RestMinutes,
    int OvertimeMinutes,
    int AvailableMinutes,
    string? ObjectiveMode = null,
    string? SolverOutcome = null);

/// <summary>A run that did not produce a trip (the day it failed on is in the message).</summary>
public sealed record TripPaceFailure(string PersonaId, TravelerPace Pace, string Message);

/// <summary>
/// UC-10 phase 2 (A1): the stops each pace gives per day of a multi-day trip, planned by the real <see cref="TripPlanner"/>.
/// The ADR-002 D2 targets exist only for an 8-hour day, so other lengths are reported without a verdict.
/// </summary>
public sealed record TripPaceEvidenceReport(
    int HoursPerDay,
    int Days,
    IReadOnlyList<TripPaceDay> Rows,
    IReadOnlyList<TripPaceFailure> Failures,
    int? UniformVisitMinutes = null,
    string? Corpus = null,
    IReadOnlyDictionary<string, string?>? Overrides = null)
{
    public const int D2HoursPerDay = 8;

    public bool HasD2Verdict => HoursPerDay == D2HoursPerDay;

    public IEnumerable<TripPaceDay> For(TravelerPace pace) => Rows.Where(row => row.Pace == pace);

    public double MeanStops(TravelerPace pace) => For(pace).Select(row => (double)row.Stops).DefaultIfEmpty(0).Average();

    public static bool WithinD2(TripPaceDay row)
    {
        var (min, max) = WeightedGateSummary.StopTargets[row.Pace];
        return row.Stops >= min && row.Stops <= max;
    }

    public bool AllDaysWithinD2 => HasD2Verdict && Rows.Count > 0 && Failures.Count == 0 && Rows.All(WithinD2);

    public string Render(string date)
    {
        var invariant = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.AppendLine(invariant, $"# UC-10 pace check, {Days}-day trip, {HoursPerDay} h per day ({date})");
        text.AppendLine();
        text.AppendLine("Spec: `specs/UC-10-phase2-pace-duration-notable-spec.md` (A1). Planned by the real `TripPlanner` with the shipped `appsettings.json` (WeightedUtility), one run per persona and pace; every run uses the same trip and corpus.");
        text.AppendLine();
        text.AppendLine("## Method and limits");
        text.AppendLine();
        text.AppendLine($"- Corpus: {Corpus ?? TripPaceEvidence.LookAlikeDescription}");
        text.AppendLine(Overrides is { Count: > 0 }
            ? "- **Calibration experiment, not the shipped configuration**: `--set` " + string.Join("; ", Overrides.Select(pair => $"{pair.Key}={pair.Value}"))
            : "- Configuration: shipped `appsettings.json` unchanged.");
        text.AppendLine("- Routing: the fixture's haversine matrix (winding factor 1.4, 30 km/h), not Mapbox. Every place is open 07:00-21:00 on all seven days so each day of the trip has the same candidates.");
        text.AppendLine(UniformVisitMinutes is { } uniform
            ? $"- Visit time: every place is set to {uniform} minutes (a control run; 71% of the plannable places on Azure are exactly 60 minutes). The corpus's own durations are not used."
            : "- Visit time: the corpus's own durations (30-120 minutes per place).");
        text.AppendLine("- The ranking runs without the AI provider (rule scores only) and without behavior history.");
        text.AppendLine(HasD2Verdict
            ? "- ADR-002 D2 targets apply to this day length: Relaxed 3 ± 1 (2-4), Moderate 4-6, Fast 6-8."
            : $"- A {HoursPerDay}-hour day has no D2 target: numbers are reported without a verdict.");
        text.AppendLine();
        text.AppendLine("## Summary per pace");
        text.AppendLine();
        text.AppendLine("| Pace | Days | Mean stops | Min | Max | Target | Days in target | Empty days | Days over time |");
        text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var pace in new[] { TravelerPace.Relaxed, TravelerPace.Moderate, TravelerPace.Fast })
        {
            var rows = For(pace).ToArray();
            if (rows.Length == 0)
            {
                text.AppendLine(invariant, $"| {pace} | 0 | - | - | - | - | - | - | - |");
                continue;
            }

            var (min, max) = WeightedGateSummary.StopTargets[pace];
            var target = HasD2Verdict ? $"{min}-{max}" : "none";
            var inTarget = HasD2Verdict ? $"{rows.Count(WithinD2)}/{rows.Length}" : "n/a";
            text.AppendLine(invariant, $"| {pace} | {rows.Length} | {rows.Average(row => row.Stops):F2} | {rows.Min(row => row.Stops)} | {rows.Max(row => row.Stops)} | {target} | {inTarget} | {rows.Count(row => row.Stops == 0)} | {rows.Count(row => row.OvertimeMinutes > 0)} |");
        }

        text.AppendLine();
        text.AppendLine("## Verdict");
        text.AppendLine();
        if (!HasD2Verdict)
        {
            text.AppendLine("Report only (no D2 target for this day length).");
        }
        else if (Failures.Count > 0)
        {
            text.AppendLine(invariant, $"**Not conclusive**: {Failures.Count} run(s) did not produce a trip (see below).");
        }
        else
        {
            text.AppendLine(AllDaysWithinD2
                ? "**Pass (AC-A1.3)**: every day of every run is inside the D2 range of its pace and no day is empty."
                : "**Off target (AC-A1.3)**: some days fall outside the D2 range of their pace; the days are listed below. A change of `PaceParams` is a separate decision for the project owner.");
        }

        var ordered = MeanStops(TravelerPace.Relaxed) <= MeanStops(TravelerPace.Moderate)
            && MeanStops(TravelerPace.Moderate) <= MeanStops(TravelerPace.Fast);
        text.AppendLine();
        text.AppendLine($"Mean stops never decrease from Relaxed to Moderate to Fast: {(ordered ? "yes" : "NO")}.");

        if (Failures.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("## Runs without a trip");
            text.AppendLine();
            foreach (var failure in Failures)
            {
                text.AppendLine(invariant, $"- {failure.PersonaId} / {failure.Pace}: {failure.Message}");
            }
        }

        text.AppendLine();
        text.AppendLine("## Every day");
        text.AppendLine();
        text.AppendLine("| Persona | Pace | Day | Stops | Travel min | Rest min | Over time min | Mode | Solver | In D2 |");
        text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var row in Rows.OrderBy(row => row.PersonaId).ThenBy(row => row.Pace).ThenBy(row => row.DayNo))
        {
            var verdict = HasD2Verdict ? (WithinD2(row) ? "yes" : "no") : "n/a";
            text.AppendLine(invariant, $"| {row.PersonaId} | {row.Pace} | {row.DayNo} | {row.Stops} | {row.TravelMinutes} | {row.RestMinutes} | {row.OvertimeMinutes} | {row.ObjectiveMode ?? "-"} | {row.SolverOutcome ?? "-"} | {verdict} |");
        }

        return text.ToString();
    }
}

public static class TripPaceEvidence
{
    private static readonly TravelerPace[] Paces = [TravelerPace.Relaxed, TravelerPace.Moderate, TravelerPace.Fast];

    public const string LookAlikeDescription =
        "`LookAlikeCityFactory` (54 simulated places with real Da Nang names, synthetic positions and scores). "
        + "The real 19-place Da Nang fixture has only 17 plannable places, too few for three days.";

    public const string RealDaNangDescription =
        "the real Da Nang fixture `CreateDaNangV3bData` (19 places, 17 plannable; the corpus the D2 targets were calibrated on). "
        + "Too few places for several days, so it is meant for a one-day control.";

    /// <param name="personas">Persona ids to run; null runs all five of the Da Nang fixture.</param>
    public static async Task<TripPaceEvidenceReport> RunAsync(
        WeightedGateConfiguration configuration,
        int hoursPerDay,
        int days,
        IReadOnlyCollection<string>? personas = null,
        int? uniformVisitMinutes = null,
        bool realDaNang = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var city = realDaNang ? SchedulingBenchmarkScenarioFactory.CreateDaNangV3bData() : LookAlikeCityFactory.Create();
        var chosenPersonas = SchedulingBenchmarkScenarioFactory.CreateDaNangV3bData().Personas
            .Where(persona => personas is null || personas.Contains(persona.Id))
            .ToArray();
        var rows = new List<TripPaceDay>();
        var failures = new List<TripPaceFailure>();

        foreach (var persona in chosenPersonas)
        {
            foreach (var pace in Paces)
            {
                await using var dbContext = TestDbContext.Create();
                await SeedAsync(dbContext, city, persona, pace, uniformVisitMinutes);
                var result = await PlanAsync(dbContext, configuration, city, hoursPerDay, days, cancellationToken);
                if (result.IsFailure)
                {
                    failures.Add(new TripPaceFailure(persona.Id, pace, result.ErrorMessage ?? "unknown"));
                    continue;
                }

                rows.AddRange(result.Value.Days.Select(day => ToRow(persona.Id, pace, day)));
            }
        }

        return new TripPaceEvidenceReport(hoursPerDay, days, rows, failures, uniformVisitMinutes, realDaNang ? RealDaNangDescription : LookAlikeDescription,
            configuration.Overrides);
    }

    private static Task<TripMate.Application.Common.Models.Result<TripPlan>> PlanAsync(
        TestDbContext dbContext,
        WeightedGateConfiguration configuration,
        CityBenchmarkScenarioData city,
        int hoursPerDay,
        int days,
        CancellationToken cancellationToken)
    {
        var planner = new TripPlanner(
            dbContext,
            new FixtureRouting(),
            new PoiRankingOrchestrator(
                new PersonalBehaviorFeatureAggregator(dbContext),
                new TripPlannerTests.CountingRankingProvider(),
                configuration.Ranking,
                false,
                NullLogger<PoiRankingOrchestrator>.Instance),
            configuration.Generation,
            weightedInputsFactory: new WeightedRequestInputsFactory(
                new PersonalParamsFactory(Options.Create(configuration.Personalization)),
                timeFitOptions: Options.Create(configuration.TimeFit)));
        var start = new TimeOnly(8, 0);
        var command = TripTestData.Command(days) with
        {
            Days = Enumerable.Range(0, days)
                .Select(_ => new TripDayHours(start, start.AddHours(hoursPerDay)))
                .ToArray(),
            StartLatitude = city.Start.Latitude,
            StartLongitude = city.Start.Longitude,
            ExplorationLatitude = city.Start.Latitude,
            ExplorationLongitude = city.Start.Longitude,
            SearchRadiusKm = 30m,
        };
        return planner.PlanAsync(command, _ => Task.FromResult(true), cancellationToken);
    }

    private static TripPaceDay ToRow(string personaId, TravelerPace pace, TripDayPlan day)
    {
        var items = day.Plan.Items;
        var rest = items
            .Where(item => item.Kind == ItineraryItemKind.Rest)
            .Sum(item => (int)(item.PlannedDepartureUtc - item.PlannedArrivalUtc).TotalMinutes);
        var travel = items.Sum(item => item.TravelDurationToNextMinutes ?? 0)
            + (day.Plan.InitialLeg?.DurationMinutes ?? 0)
            + (day.Plan.ReturnLeg?.DurationMinutes ?? 0);
        var window = day.Frame.StartAtUtc.AddMinutes(day.Frame.AvailableMinutes);
        var overtime = Math.Max(0, (int)Math.Ceiling((day.Plan.EndAtUtc - window).TotalMinutes));
        return new TripPaceDay(
            personaId,
            pace,
            day.Frame.DayNo,
            items.Count(item => item.Kind == ItineraryItemKind.Visit),
            travel,
            rest,
            overtime,
            day.Frame.AvailableMinutes,
            day.Plan.Provenance?.ObjectiveMode,
            day.Plan.Provenance?.SolverOutcome);
    }

    private static async Task SeedAsync(
        TestDbContext dbContext,
        CityBenchmarkScenarioData city,
        BenchmarkPersonaData persona,
        TravelerPace pace,
        int? uniformVisitMinutes)
    {
        var categories = new Dictionary<string, PoiCategory>(StringComparer.Ordinal);
        var tags = new Dictionary<string, Tag>(StringComparer.OrdinalIgnoreCase);
        var seeded = new List<(PointOfInterest Poi, BenchmarkPoiData Data)>();
        foreach (var data in city.Pois)
        {
            if (!categories.TryGetValue(data.CategoryName, out var category))
            {
                category = PoiCategory.Create(data.CategoryName, null);
                categories[data.CategoryName] = category;
            }

            var poi = PointOfInterest.Create(
                category,
                data.Name,
                data.Location.Latitude,
                data.Location.Longitude,
                1,
                TripTestData.Now,
                indoorOutdoor: data.IndoorOutdoor,
                averageVisitDurationMinutes: uniformVisitMinutes ?? data.VisitDurationMinutes,
                hasShelter: data.HasShelter);
            poi.ConfigurePlanningMetadata(data.EstimatedVisitCost, "https://example.com/poi", TripTestData.Now);
            for (byte day = 0; day < 7; day++)
            {
                poi.AddOpeningHour(PoiOpeningHour.Create(day, new TimeOnly(7, 0), new TimeOnly(21, 0), false));
            }

            foreach (var tagName in data.Tags)
            {
                if (!tags.TryGetValue(tagName, out var tag))
                {
                    tag = Tag.Create(tagName);
                    tags[tagName] = tag;
                }

                poi.AddTag(tag);
            }

            dbContext.PointsOfInterest.Add(poi);
            seeded.Add((poi, data));
        }

        var profile = TravelerProfile.CreateEmpty(TripTestData.Command().TravelerUserId, TripTestData.Now);
        profile.ReplacePreferences(
            persona.Tags.Count == 0 ? null : JsonSerializer.Serialize(persona.Tags),
            TransportMode.Motorbike,
            pace,
            persona.Risk,
            foodPreferencesJson: null,
            TripTestData.Now);
        dbContext.TravelerProfiles.Add(profile);
        await dbContext.SaveChangesAsync();

        // Scenic and photo scores have no public setter; the fixture's values are written straight to the store.
        foreach (var (poi, data) in seeded)
        {
            dbContext.Entry(poi).Property(item => item.ScenicScore).CurrentValue = data.ScenicScore;
            dbContext.Entry(poi).Property(item => item.PhotoRating).CurrentValue = data.PhotoRating;
        }

        await dbContext.SaveChangesAsync();
    }

    /// <summary>The fixture's haversine matrix, so a leg takes the same minutes whichever points are asked for.</summary>
    private sealed class FixtureRouting : IRouteDurationProvider
    {
        public Task<RouteDurationMatrix> GetMatrixAsync(
            IReadOnlyList<RoutePoint> points,
            TransportMode transportMode,
            CancellationToken cancellationToken) =>
            Task.FromResult(SchedulingBenchmarkScenarioFactory.CreateMatrix(points));
    }
}