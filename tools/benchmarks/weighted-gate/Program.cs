// ADR-002 (G4b): measures the WeightedUtility switch gate on the shipped configuration.
// Usage (from the repository root):
//   dotnet run -c Release --project tools/benchmarks/weighted-gate -- [--label name] [--samples 3] [--warmup 1] [--set "Key=Value;Key2=Value2"]
// Writes docs/benchmarks/UC-10-weighted-gate-<yyyy-MM-dd>[-<label>].md and .csv, and exits 1 when the gate fails. --set runs a
// calibration experiment on top of appsettings.json; the report then says it is not the shipped configuration.
using System.Globalization;

using TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Shadow;
using TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Weighted;
using TripMate.Application.UnitTests.Features.Scheduling.Fixtures;
using TripMate.Application.UnitTests.Features.Scheduling.Golden;
using TripMate.Domain.Enums;

var arguments = ParseArguments(args);
var samples = int.Parse(arguments.GetValueOrDefault("samples", "3"), CultureInfo.InvariantCulture);
var warmup = int.Parse(arguments.GetValueOrDefault("warmup", "1"), CultureInfo.InvariantCulture);
var label = arguments.GetValueOrDefault("label");
if (label is not null && !label.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)))
{
    Console.Error.WriteLine("--label must be lowercase ASCII letters and digits.");
    return 2;
}

// --set "Key=Value;Key2=Value2" overrides the shipped configuration for calibration experiments.
var overrides = arguments.GetValueOrDefault("set")?
    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(pair => pair.Split('=', 2))
    .ToDictionary(pair => pair[0], pair => (string?)pair[1]);
var root = WeightedGateConfiguration.FindRepositoryRoot(Directory.GetCurrentDirectory());
// --ai-ranking http://localhost:8000/v1/rank-pois: AI ranking on vs off with the team AI service (bge-m3). The API key is
// read from TRIPMATE_AI_API_KEY and never printed.
if (arguments.TryGetValue("ai-ranking", out var aiEndpoint))
{
    var aiDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var aiReport = await AiRankingComparison.RunAsync(root, aiEndpoint, aiDate);
    var aiOutput = Path.Combine(root, "docs", "benchmarks", $"UC-10-ai-ranking-{aiDate}{(label is null ? string.Empty : "-" + label)}.md");
    await File.WriteAllTextAsync(aiOutput, aiReport);
    Console.WriteLine(aiOutput);
    return 0;
}

// --behavior-learning http://localhost:8000/v1/rank-pois [--rounds 5]: UC-10 item 6 acceptance. Simulated travelers with a
// hidden taste take several trips; the report shows how well each trip fits that taste, with and without behavior learning.
// Exits 1 when the acceptance criteria fail. The API key is read from TRIPMATE_AI_API_KEY and never printed.
if (arguments.TryGetValue("behavior-learning", out var learningEndpoint))
{
    var learningDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var (learningReport, learningPassed) = await BehaviorLearningBenchmark.RunAsync(
        root,
        learningEndpoint,
        int.Parse(arguments.GetValueOrDefault("rounds", "5"), CultureInfo.InvariantCulture),
        learningDate);
    var learningOutput = Path.Combine(root, "docs", "benchmarks", $"UC-10-behavior-learning-{learningDate}{(label is null ? string.Empty : "-" + label)}.md");
    await File.WriteAllTextAsync(learningOutput, learningReport);
    Console.WriteLine(learningOutput);
    Console.WriteLine(learningPassed ? "Behavior learning PASSED" : "Behavior learning FAILED");
    return learningPassed ? 0 : 1;
}

// --load "1,4,8" [--rounds 2] [--cpus 2]: local load test (ADR-002 §8) instead of the gate. Start the process with
// DOTNET_gcServer=1 (ASP.NET default) and DOTNET_PROCESSOR_COUNT matching --cpus so the thread pool sees the same limit.
if (arguments.TryGetValue("load", out var load))
{
    if (arguments.TryGetValue("cpus", out var cpus))
    {
        System.Diagnostics.Process.GetCurrentProcess().ProcessorAffinity =
            (nint)((1L << int.Parse(cpus, CultureInfo.InvariantCulture)) - 1);
    }

    var loadDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var report = await LoadTest.RunAsync(
        root,
        overrides,
        load.Split(',').Select(level => int.Parse(level, CultureInfo.InvariantCulture)).ToArray(),
        int.Parse(arguments.GetValueOrDefault("rounds", "2"), CultureInfo.InvariantCulture),
        loadDate);
    var loadOutput = Path.Combine(root, "docs", "benchmarks", $"UC-10-weighted-load-{loadDate}{(label is null ? string.Empty : "-" + label)}.md");
    await File.WriteAllTextAsync(loadOutput, report);
    Console.WriteLine(loadOutput);
    return 0;
}

// --notable-corpus 0.05: UC-10 phase 2 (B1, AC-B1.3). The simulated city with a few places tagged "Nổi bật", planned with NotableWeight 0 and with
// the given weight for every persona and pace; writes docs/benchmarks/UC-10-notable-ranking-<date>[-label].md and exits 1 when AC-B1.3 fails.
if (arguments.TryGetValue("notable-corpus", out var notableWeightText))
{
    var notableDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var notableReport = await NotableRankingBenchmark.RunAsync(root, decimal.Parse(notableWeightText, CultureInfo.InvariantCulture));
    var notableOutput = Path.Combine(root, "docs", "benchmarks", $"UC-10-notable-ranking-{notableDate}{(label is null ? string.Empty : "-" + label)}.md");
    await File.WriteAllTextAsync(notableOutput, notableReport.Render(notableDate));
    Console.WriteLine(notableOutput);
    Console.WriteLine(notableReport.Passed ? "Notable ranking PASSED" : "Notable ranking FAILED");
    return notableReport.Passed ? 0 : 1;
}

// --trip-pace 8 [--days 3] [--visit-minutes 60] [--corpus real]: UC-10 phase 2 (A1) pace check. Plans a multi-day trip with the real TripPlanner for every persona
// and pace, hours per day = the value (--visit-minutes sets every place to that stay, a control run); writes docs/benchmarks/UC-10-pace-check-<date>[-label].md. Only 8 hours has D2 targets.
if (arguments.TryGetValue("trip-pace", out var tripPaceHours))
{
    var hoursPerDay = int.Parse(tripPaceHours, CultureInfo.InvariantCulture);
    var tripDays = int.Parse(arguments.GetValueOrDefault("days", "3"), CultureInfo.InvariantCulture);
    var tripDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var tripReport = await TripPaceEvidence.RunAsync(
        WeightedGateConfiguration.LoadShipped(root, overrides),
        hoursPerDay,
        tripDays,
        uniformVisitMinutes: arguments.TryGetValue("visit-minutes", out var uniformMinutes)
            ? int.Parse(uniformMinutes, CultureInfo.InvariantCulture)
            : null,
        realDaNang: string.Equals(arguments.GetValueOrDefault("corpus"), "real", StringComparison.OrdinalIgnoreCase));
    var tripOutput = Path.Combine(
        root,
        "docs",
        "benchmarks",
        $"UC-10-pace-check-{tripDate}-{hoursPerDay}h{(label is null ? string.Empty : "-" + label)}.md");
    await File.WriteAllTextAsync(tripOutput, tripReport.Render(tripDate));
    Console.WriteLine(tripOutput);
    Console.WriteLine(tripReport.HasD2Verdict ? (tripReport.AllDaysWithinD2 ? "Pace check PASSED" : "Pace check OFF TARGET") : "Pace check reported (no D2 target)");
    return 0;
}

var configuration = WeightedGateConfiguration.LoadShipped(root, overrides);
var cityData = SchedulingBenchmarkScenarioFactory.CreateDaNangV3bData();
var personas = cityData.Personas;

var latencyRuns = new List<WeightedGateRun>();
foreach (var scenario in GoldenScenarioFactory.CreateAllScenarios().Where(scenario => scenario.Id.StartsWith("grid-c", StringComparison.Ordinal)))
{
    foreach (var persona in personas)
    {
        latencyRuns.Add(await WeightedGateExecutor.RunAsync(scenario, persona, configuration, warmup, samples));
    }
}

var cityScenario = SchedulingBenchmarkScenarioFactory.CreateScenario(cityData);
var paceRuns = new List<WeightedGateRun>();
foreach (var persona in personas.Where(persona => SchedulingBenchmarkScenarioFactory.CreateProfile(persona, cityData.StartAtUtc) is not null))
{
    foreach (var pace in new[] { TravelerPace.Relaxed, TravelerPace.Moderate, TravelerPace.Fast })
    {
        paceRuns.Add(await WeightedGateExecutor.RunAsync(cityScenario, persona with { Pace = pace }, configuration, warmup, samples));
    }
}

// --reference-nodes N (G5): solve every latency request once more with N nodes and no practical time limit, outside the timed
// runs, and report how much J the shipped node budget leaves on the table.
int? referenceNodes = arguments.TryGetValue("reference-nodes", out var referenceText)
    ? int.Parse(referenceText, CultureInfo.InvariantCulture)
    : null;
if (referenceNodes is { } nodes)
{
    var reference = WeightedGateConfiguration.LoadShipped(
        root,
        new Dictionary<string, string?>(overrides ?? new Dictionary<string, string?>())
        {
            ["SchedulingGeneration:Csp:WeightedMaxNodes"] = nodes.ToString(CultureInfo.InvariantCulture),
            ["SchedulingGeneration:Csp:TimeLimitMilliseconds"] = "600000",
        });
    var scenarios = GoldenScenarioFactory.CreateAllScenarios().ToDictionary(scenario => scenario.Id);
    for (var index = 0; index < latencyRuns.Count; index++)
    {
        var run = latencyRuns[index];
        var best = await WeightedGateExecutor.RunAsync(
            scenarios[run.ScenarioId], personas.Single(persona => persona.Id == run.PersonaId), reference, 0, 1);
        latencyRuns[index] = run with { ReferenceObjective = best.ModelObjective };
    }
}

var summary = WeightedGateSummary.Create(latencyRuns, paceRuns);
var runDate = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
var markdown = WeightedGateMarkdownRenderer.Render(
    summary,
    configuration,
    paceRuns,
    runDate,
    Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? Environment.MachineName,
    Environment.ProcessorCount,
    warmup,
    samples,
    referenceNodes);
var output = Path.Combine(root, "docs", "benchmarks", $"UC-10-weighted-gate-{runDate}{(label is null ? string.Empty : "-" + label)}.md");
await File.WriteAllTextAsync(output, markdown);
await File.WriteAllLinesAsync(
    Path.ChangeExtension(output, ".csv"),
    new[] { "group,scenario,candidates,persona,pace,feasible,stops,model_objective,heuristic_objective,greedy_objective,outcome,search_completed,node_limit,time_limit,nodes,evaluator_calls,csp_ms,p95_ms,visits,categories,reference_objective" }
        .Concat(latencyRuns.Select(run => Row("latency", run)))
        .Concat(paceRuns.Select(run => Row("pace", run))));
Console.WriteLine(output);
Console.WriteLine(summary.Passed ? "Gate PASSED" : "Gate FAILED");
return summary.Passed ? 0 : 1;

static string Row(string group, WeightedGateRun run) => string.Join(',',
    group,
    run.ScenarioId,
    run.CandidateCount.ToString(CultureInfo.InvariantCulture),
    run.PersonaId,
    run.Pace,
    run.Feasible,
    run.StopCount.ToString(CultureInfo.InvariantCulture),
    run.ModelObjective?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
    run.HeuristicObjective?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
    run.GreedyObjective?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
    run.Outcome ?? string.Empty,
    run.SearchCompleted?.ToString() ?? string.Empty,
    run.NodeLimitReached,
    run.TimeLimitReached,
    run.NodesExpanded.ToString(CultureInfo.InvariantCulture),
    run.EvaluatorCalls.ToString(CultureInfo.InvariantCulture),
    run.CspElapsedMs.ToString("F1", CultureInfo.InvariantCulture),
    SolverComparisonReport.Percentile(run.SamplesMs, 0.95).ToString("F1", CultureInfo.InvariantCulture),
    string.Join(";", run.VisitPoiIds),
    string.Join(";", run.VisitCategories).Replace(",", " ", StringComparison.Ordinal),
    run.ReferenceObjective?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);

static Dictionary<string, string> ParseArguments(string[] values)
{
    var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var index = 0; index < values.Length; index += 2)
    {
        if (index + 1 >= values.Length || !values[index].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException("Arguments must be '--name value' pairs.");
        }

        parsed[values[index][2..]] = values[index + 1];
    }

    return parsed;
}
