# UC-10 pace check, 1-day trip, 8 h per day (2026-12-15)

Spec: `specs/UC-10-phase2-pace-duration-notable-spec.md` (A1). Planned by the real `TripPlanner` with the shipped `appsettings.json` (WeightedUtility), one run per persona and pace; every run uses the same trip and corpus.

## Method and limits

- Corpus: `LookAlikeCityFactory` (54 simulated places with real Da Nang names, synthetic positions and scores). The real 19-place Da Nang fixture has only 17 plannable places, too few for three days.
- Configuration: shipped `appsettings.json` unchanged.
- Routing: the fixture's haversine matrix (winding factor 1.4, 30 km/h), not Mapbox. Every place is open 07:00-21:00 on all seven days so each day of the trip has the same candidates.
- Visit time: the corpus's own durations (30-120 minutes per place).
- The ranking runs without the AI provider (rule scores only) and without behavior history.
- ADR-002 D2 targets apply to this day length: Relaxed 3 ± 1 (2-4), Moderate 4-6, Fast 6-8.

## Summary per pace

| Pace | Days | Mean stops | Min | Max | Target | Days in target | Empty days | Days over time |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Relaxed | 5 | 2.20 | 1 | 3 | 2-4 | 4/5 | 0 | 0 |
| Moderate | 5 | 2.40 | 1 | 4 | 4-6 | 1/5 | 0 | 0 |
| Fast | 5 | 2.80 | 1 | 4 | 6-8 | 0/5 | 0 | 0 |

## Verdict

**Off target (AC-A1.3)**: some days fall outside the D2 range of their pace; the days are listed below. A change of `PaceParams` is a separate decision for the project owner.

Mean stops never decrease from Relaxed to Moderate to Fast: yes.

## Every day

| Persona | Pace | Day | Stops | Travel min | Rest min | Over time min | Mode | Solver | In D2 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| ActiveExplorerFast | Relaxed | 1 | 3 | 28 | 0 | 0 | WeightedUtility | csp | yes |
| ActiveExplorerFast | Moderate | 1 | 4 | 36 | 0 | 0 | WeightedUtility | csp | yes |
| ActiveExplorerFast | Fast | 1 | 4 | 36 | 0 | 0 | WeightedUtility | csp | no |
| CultureEnthusiast | Relaxed | 1 | 1 | 12 | 0 | 0 | WeightedUtility | csp | no |
| CultureEnthusiast | Moderate | 1 | 1 | 12 | 0 | 0 | WeightedUtility | csp | no |
| CultureEnthusiast | Fast | 1 | 1 | 12 | 0 | 0 | WeightedUtility | csp | no |
| DefaultGeneralist | Relaxed | 1 | 2 | 23 | 0 | 0 | WeightedUtility | csp | yes |
| DefaultGeneralist | Moderate | 1 | 2 | 23 | 0 | 0 | WeightedUtility | csp | no |
| DefaultGeneralist | Fast | 1 | 3 | 32 | 0 | 0 | WeightedUtility | csp | no |
| FoodLoverRelaxed | Relaxed | 1 | 2 | 27 | 0 | 0 | WeightedUtility | csp | yes |
| FoodLoverRelaxed | Moderate | 1 | 2 | 27 | 0 | 0 | WeightedUtility | csp | no |
| FoodLoverRelaxed | Fast | 1 | 3 | 40 | 0 | 0 | WeightedUtility | csp | no |
| ScenicPhotography | Relaxed | 1 | 3 | 29 | 0 | 0 | WeightedUtility | csp | yes |
| ScenicPhotography | Moderate | 1 | 3 | 29 | 0 | 0 | WeightedUtility | csp | no |
| ScenicPhotography | Fast | 1 | 3 | 29 | 0 | 0 | WeightedUtility | csp | no |
