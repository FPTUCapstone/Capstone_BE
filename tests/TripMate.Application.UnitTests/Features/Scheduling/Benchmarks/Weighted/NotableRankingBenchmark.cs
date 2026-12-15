using System.Globalization;
using System.Text;

using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Shadow;
using TripMate.Application.UnitTests.Features.Scheduling.Fixtures;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Scheduling.Benchmarks.Weighted;

/// <summary>
/// UC-10 phase 2 (B1, AC-B1.3): the simulated 54-place city with a fixed few places tagged "Nổi bật" (about 7%, like the
/// share the plan allows in production). The simulated city is a copy; the shared fixtures are not edited.
/// </summary>
public static class NotableCorpus
{
    public const string NotableTagName = "Nổi bật";

    /// <summary>Ids of <see cref="LookAlikeCityFactory"/> places tagged as notable: one or two per family, spread over the city.</summary>
    public static readonly IReadOnlySet<long> NotableIds = new HashSet<long> { 3, 11, 24, 37 };

    public static CityBenchmarkScenarioData Create()
    {
        var city = LookAlikeCityFactory.Create();
        return city with
        {
            Pois = city.Pois
                .Select(poi => NotableIds.Contains(poi.Id) ? poi with { Tags = [.. poi.Tags, NotableTagName] } : poi)
                .ToArray(),
            Personas = SchedulingBenchmarkScenarioFactory.CreateDaNangV3bData().Personas,
        };
    }
}

/// <summary>Measured outcome of one persona and pace with one notable weight.</summary>
public sealed record NotableRankingRow(
    string PersonaId,
    TravelerPace Pace,
    decimal NotableWeight,
    int Stops,
    int OptionalStops,
    int NotableStops,
    int InterestMatchedStops);

/// <summary>AC-B1.3: notable weight 0 against the proposed weight, same corpus, same personas, same paces.</summary>
public sealed record NotableRankingReport(decimal ProposedWeight, IReadOnlyList<NotableRankingRow> Rows)
{
    private IEnumerable<NotableRankingRow> At(decimal weight) => Rows.Where(row => row.NotableWeight == weight);

    public int NotableStops(decimal weight) => At(weight).Sum(row => row.NotableStops);

    public int OptionalStops(decimal weight) => At(weight).Sum(row => row.OptionalStops);

    public double NotableShare(decimal weight) => OptionalStops(weight) == 0 ? 0 : (double)NotableStops(weight) / OptionalStops(weight);

    public double MeanStops(decimal weight, TravelerPace pace) =>
        At(weight).Where(row => row.Pace == pace).Select(row => (double)row.Stops).DefaultIfEmpty(0).Average();

    public int InterestMatched(decimal weight, string personaId) =>
        At(weight).Where(row => row.PersonaId == personaId).Sum(row => row.InterestMatchedStops);

    public IEnumerable<string> PersonaIds => Rows.Select(row => row.PersonaId).Distinct().Order(StringComparer.Ordinal);

    public bool NotableShareRises => NotableShare(ProposedWeight) > NotableShare(0m);

    public bool InterestMatchedDoesNotDrop => PersonaIds.All(id => InterestMatched(ProposedWeight, id) >= InterestMatched(0m, id));

    public bool MeanStopsNotWorse => new[] { TravelerPace.Relaxed, TravelerPace.Moderate, TravelerPace.Fast }
        .All(pace => MeanStops(ProposedWeight, pace) >= MeanStops(0m, pace));

    public bool Passed => NotableShareRises && InterestMatchedDoesNotDrop && MeanStopsNotWorse;

    public string Render(string date)
    {
        var invariant = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.AppendLine(invariant, $"# UC-10 phase 2: notable places in the ranking, weight 0 against {ProposedWeight} ({date})");
        text.AppendLine();
        text.AppendLine("Spec: `specs/UC-10-phase2-pace-duration-notable-spec.md` (B1, AC-B1.3). One day of 8 hours planned by the shipped WeightedUtility solver, one run per persona and pace, with the ranking's `NotableWeight` set to 0 and to the proposed value; nothing else differs.");
        text.AppendLine();
        text.AppendLine("## Method and limits");
        text.AppendLine();
        text.AppendLine($"- Corpus: `NotableCorpus`, the simulated 54-place city (`LookAlikeCityFactory`) with {NotableCorpus.NotableIds.Count} places tagged \"Nổi bật\" (ids {string.Join(", ", NotableCorpus.NotableIds.Order())}, {NotableCorpus.NotableIds.Count * 100.0 / 54:F1}%). Positions, scores and durations are synthetic.");
        text.AppendLine("- Personas: the four of the Da Nang fixture that have a traveler profile (the profile-less default is left out); paces Relaxed, Moderate, Fast.");
        text.AppendLine("- An optional stop is interest-matched when one of its tags is one of the persona's interests (production normalization).");
        text.AppendLine("- The ranking runs without the AI provider and without behavior history.");
        text.AppendLine();
        text.AppendLine("## Result");
        text.AppendLine();
        text.AppendLine("| Measure | Weight 0 | Proposed |");
        text.AppendLine("| --- | --- | --- |");
        text.AppendLine(invariant, $"| Notable stops / optional stops | {NotableStops(0m)} / {OptionalStops(0m)} ({NotableShare(0m):P1}) | {NotableStops(ProposedWeight)} / {OptionalStops(ProposedWeight)} ({NotableShare(ProposedWeight):P1}) |");
        foreach (var pace in new[] { TravelerPace.Relaxed, TravelerPace.Moderate, TravelerPace.Fast })
        {
            text.AppendLine(invariant, $"| Mean stops, {pace} | {MeanStops(0m, pace):F2} | {MeanStops(ProposedWeight, pace):F2} |");
        }

        text.AppendLine();
        text.AppendLine("Interest-matched optional stops per persona (all paces):");
        text.AppendLine();
        text.AppendLine("| Persona | Weight 0 | Proposed |");
        text.AppendLine("| --- | --- | --- |");
        foreach (var id in PersonaIds)
        {
            text.AppendLine(invariant, $"| {id} | {InterestMatched(0m, id)} | {InterestMatched(ProposedWeight, id)} |");
        }

        text.AppendLine();
        text.AppendLine("## Verdict");
        text.AppendLine();
        text.AppendLine($"- Notable share of visited optional stops rises: {(NotableShareRises ? "yes" : "NO")}.");
        text.AppendLine($"- Interest-matched optional stops do not drop for any persona: {(InterestMatchedDoesNotDrop ? "yes" : "NO")}.");
        text.AppendLine($"- Mean stops per pace not worse than weight 0: {(MeanStopsNotWorse ? "yes" : "NO")}. (The Moderate and Fast targets of ADR-002 D2 are already missed at weight 0 because of the diversity caps; this check only shows the notable weight does not make it worse.)");
        text.AppendLine();
        text.AppendLine(Passed
            ? "**Pass (AC-B1.3).** The weight may be proposed for `appsettings.json`, in its own change, once the notable group is under 10% of the plannable places (AC-B3.1)."
            : "**Fail (AC-B1.3).** Keep `NotableWeight` at 0 and tell the project owner.");
        text.AppendLine();
        text.AppendLine("## Every run");
        text.AppendLine();
        text.AppendLine("| Persona | Pace | Weight | Stops | Optional | Notable | Interest-matched |");
        text.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
        foreach (var row in Rows.OrderBy(row => row.PersonaId, StringComparer.Ordinal).ThenBy(row => row.Pace).ThenBy(row => row.NotableWeight))
        {
            text.AppendLine(invariant, $"| {row.PersonaId} | {row.Pace} | {row.NotableWeight} | {row.Stops} | {row.OptionalStops} | {row.NotableStops} | {row.InterestMatchedStops} |");
        }

        return text.ToString();
    }
}

public static class NotableRankingBenchmark
{
    private static readonly TravelerPace[] Paces = [TravelerPace.Relaxed, TravelerPace.Moderate, TravelerPace.Fast];

    public static async Task<NotableRankingReport> RunAsync(string repositoryRoot, decimal proposedWeight, CancellationToken cancellationToken = default)
    {
        var city = NotableCorpus.Create();
        var scenario = SchedulingBenchmarkScenarioFactory.CreateScenario(city);
        var tagsById = city.Pois.ToDictionary(poi => poi.Id, poi => poi.Tags);
        var personas = city.Personas
            .Where(persona => SchedulingBenchmarkScenarioFactory.CreateProfile(persona, city.StartAtUtc) is not null)
            .ToArray();
        var rows = new List<NotableRankingRow>();
        foreach (var weight in new[] { 0m, proposedWeight })
        {
            var configuration = WeightedGateConfiguration.LoadShipped(
                repositoryRoot,
                new Dictionary<string, string?> { ["Personalization:NotableWeight"] = weight.ToString(CultureInfo.InvariantCulture) });
            foreach (var persona in personas)
            {
                var interests = persona.Tags.Select(WeightedGateExecutor.NormalizeInterest).ToHashSet(StringComparer.Ordinal);
                foreach (var pace in Paces)
                {
                    var run = await WeightedGateExecutor.RunAsync(scenario, persona with { Pace = pace }, configuration, 0, 1, cancellationToken);
                    rows.Add(new NotableRankingRow(
                        persona.Id,
                        pace,
                        weight,
                        run.StopCount,
                        run.OptionalVisitPoiIds.Count,
                        run.OptionalVisitPoiIds.Count(id => NotablePoiTag.IsNotable(tagsById[id])),
                        run.OptionalVisitPoiIds.Count(id => tagsById[id].Any(tag => interests.Contains(WeightedGateExecutor.NormalizeInterest(tag))))));
                }
            }
        }

        return new NotableRankingReport(proposedWeight, rows);
    }
}