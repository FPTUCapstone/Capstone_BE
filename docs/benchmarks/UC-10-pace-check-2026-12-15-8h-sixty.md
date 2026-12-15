# UC-10 pace check, 3-day trip, 8 h per day (2026-12-15)

Spec: `specs/UC-10-phase2-pace-duration-notable-spec.md` (A1). Planned by the real `TripPlanner` with the shipped `appsettings.json` (WeightedUtility), one run per persona and pace; every run uses the same trip and corpus.

## Method and limits

- Corpus: `LookAlikeCityFactory` (54 simulated places with real Da Nang names, synthetic positions and scores). The real 19-place Da Nang fixture has only 17 plannable places, too few for three days.
- Configuration: shipped `appsettings.json` unchanged.
- Routing: the fixture's haversine matrix (winding factor 1.4, 30 km/h), not Mapbox. Every place is open 07:00-21:00 on all seven days so each day of the trip has the same candidates.
- Visit time: every place is set to 60 minutes (a control run; 71% of the plannable places on Azure are exactly 60 minutes). The corpus's own durations are not used.
- The ranking runs without the AI provider (rule scores only) and without behavior history.
- ADR-002 D2 targets apply to this day length: Relaxed 3 ± 1 (2-4), Moderate 4-6, Fast 6-8.

## Summary per pace

| Pace | Days | Mean stops | Min | Max | Target | Days in target | Empty days | Days over time |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Relaxed | 15 | 2.93 | 2 | 3 | 2-4 | 15/15 | 0 | 0 |
| Moderate | 15 | 3.33 | 2 | 4 | 4-6 | 6/15 | 0 | 0 |
| Fast | 15 | 3.40 | 3 | 4 | 6-8 | 0/15 | 0 | 0 |

## Verdict

**Off target (AC-A1.3)**: some days fall outside the D2 range of their pace; the days are listed below. A change of `PaceParams` is a separate decision for the project owner.

Mean stops never decrease from Relaxed to Moderate to Fast: yes.

## Every day

| Persona | Pace | Day | Stops | Travel min | Rest min | Over time min | Mode | Solver | In D2 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| ActiveExplorerFast | Relaxed | 1 | 3 | 38 | 0 | 0 | WeightedUtility | csp | yes |
| ActiveExplorerFast | Relaxed | 2 | 3 | 36 | 0 | 0 | WeightedUtility | csp | yes |
| ActiveExplorerFast | Relaxed | 3 | 3 | 32 | 0 | 0 | WeightedUtility | csp | yes |
| ActiveExplorerFast | Moderate | 1 | 4 | 38 | 0 | 0 | WeightedUtility | csp | yes |
| ActiveExplorerFast | Moderate | 2 | 4 | 39 | 0 | 0 | WeightedUtility | csp | yes |
| ActiveExplorerFast | Moderate | 3 | 4 | 37 | 0 | 0 | WeightedUtility | csp | yes |
| ActiveExplorerFast | Fast | 1 | 4 | 38 | 0 | 0 | WeightedUtility | csp | no |
| ActiveExplorerFast | Fast | 2 | 4 | 39 | 0 | 0 | WeightedUtility | csp | no |
| ActiveExplorerFast | Fast | 3 | 4 | 37 | 0 | 0 | WeightedUtility | csp | no |
| CultureEnthusiast | Relaxed | 1 | 3 | 35 | 0 | 0 | WeightedUtility | csp | yes |
| CultureEnthusiast | Relaxed | 2 | 3 | 38 | 0 | 0 | WeightedUtility | csp | yes |
| CultureEnthusiast | Relaxed | 3 | 3 | 37 | 0 | 0 | WeightedUtility | csp | yes |
| CultureEnthusiast | Moderate | 1 | 3 | 35 | 0 | 0 | WeightedUtility | csp | no |
| CultureEnthusiast | Moderate | 2 | 3 | 38 | 0 | 0 | WeightedUtility | csp | no |
| CultureEnthusiast | Moderate | 3 | 3 | 37 | 0 | 0 | WeightedUtility | csp | no |
| CultureEnthusiast | Fast | 1 | 3 | 35 | 0 | 0 | WeightedUtility | csp | no |
| CultureEnthusiast | Fast | 2 | 3 | 38 | 0 | 0 | WeightedUtility | csp | no |
| CultureEnthusiast | Fast | 3 | 3 | 37 | 0 | 0 | WeightedUtility | csp | no |
| DefaultGeneralist | Relaxed | 1 | 3 | 30 | 0 | 0 | WeightedUtility | csp | yes |
| DefaultGeneralist | Relaxed | 2 | 3 | 32 | 0 | 0 | WeightedUtility | csp | yes |
| DefaultGeneralist | Relaxed | 3 | 2 | 25 | 0 | 0 | WeightedUtility | csp | yes |
| DefaultGeneralist | Moderate | 1 | 3 | 30 | 0 | 0 | WeightedUtility | csp | no |
| DefaultGeneralist | Moderate | 2 | 3 | 32 | 0 | 0 | WeightedUtility | csp | no |
| DefaultGeneralist | Moderate | 3 | 2 | 25 | 0 | 0 | WeightedUtility | csp | no |
| DefaultGeneralist | Fast | 1 | 3 | 30 | 0 | 0 | WeightedUtility | csp | no |
| DefaultGeneralist | Fast | 2 | 3 | 32 | 0 | 0 | WeightedUtility | csp | no |
| DefaultGeneralist | Fast | 3 | 3 | 41 | 0 | 0 | WeightedUtility | csp | no |
| FoodLoverRelaxed | Relaxed | 1 | 3 | 32 | 0 | 0 | WeightedUtility | csp | yes |
| FoodLoverRelaxed | Relaxed | 2 | 3 | 30 | 0 | 0 | WeightedUtility | csp | yes |
| FoodLoverRelaxed | Relaxed | 3 | 3 | 29 | 0 | 0 | WeightedUtility | csp | yes |
| FoodLoverRelaxed | Moderate | 1 | 3 | 32 | 0 | 0 | WeightedUtility | csp | no |
| FoodLoverRelaxed | Moderate | 2 | 3 | 30 | 0 | 0 | WeightedUtility | csp | no |
| FoodLoverRelaxed | Moderate | 3 | 3 | 29 | 0 | 0 | WeightedUtility | csp | no |
| FoodLoverRelaxed | Fast | 1 | 3 | 32 | 0 | 0 | WeightedUtility | csp | no |
| FoodLoverRelaxed | Fast | 2 | 3 | 30 | 0 | 0 | WeightedUtility | csp | no |
| FoodLoverRelaxed | Fast | 3 | 3 | 29 | 0 | 0 | WeightedUtility | csp | no |
| ScenicPhotography | Relaxed | 1 | 3 | 29 | 0 | 0 | WeightedUtility | csp | yes |
| ScenicPhotography | Relaxed | 2 | 3 | 30 | 0 | 0 | WeightedUtility | csp | yes |
| ScenicPhotography | Relaxed | 3 | 3 | 29 | 0 | 0 | WeightedUtility | csp | yes |
| ScenicPhotography | Moderate | 1 | 4 | 42 | 0 | 0 | WeightedUtility | csp | yes |
| ScenicPhotography | Moderate | 2 | 4 | 50 | 0 | 0 | WeightedUtility | csp | yes |
| ScenicPhotography | Moderate | 3 | 4 | 40 | 0 | 0 | WeightedUtility | csp | yes |
| ScenicPhotography | Fast | 1 | 4 | 42 | 0 | 0 | WeightedUtility | csp | no |
| ScenicPhotography | Fast | 2 | 4 | 50 | 0 | 0 | WeightedUtility | csp | no |
| ScenicPhotography | Fast | 3 | 4 | 40 | 0 | 0 | WeightedUtility | csp | no |
