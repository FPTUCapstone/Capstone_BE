# UC-10 Itinerary Diversity Cap (C7): Specification

## Status

Product owner decisions D1–D5 confirmed on 2026-12-04. Architecture rationale is recorded in
[ADR-003](../docs/adr/ADR-003-diversity-cap-constraint.md).

## Problem

In `CspItinerarySolver` (`WeightedUtility` mode, ADR-002), single-day itineraries can cluster into a single POI
diversity group when the catalogue contains several high-affinity POIs of the same kind (e.g., multiple nearby pagodas
in Da Nang with tags `heritage`/`history`/`culture` scoring ~0.8 vs beaches/parks at ~0.45).

1. `ObjectiveCalculator.VisitTerm` applies only a soft diminishing-return multiplier `γ^k` (`GammaLoved = 0.9`,
   `GammaDefault = 0.7`), so a 3rd–5th `Culture & Museum` stop (0.65, 0.58, 0.52) still outscores a 0.45 `Beach` or
   `Nature` alternative.
2. Constraints C1–C6 have no per-group stop limit. In `Lexicographic` mode (the rollback mode), there is no diversity
   discount at all.
3. Midday outdoor shade currently ends at `14:30`, leaving exposed outdoor stops unpenalized during 14:30–16:00.

## Decisions (D1–D5)

### D1. Hard constraint C7: max auto-selected stops per diversity group

- Every optional, non-food, non-rest, categorized POI belongs to a diversity group from
  `PoiCategoryNames.GetDiversityGroup`:
  - `Culture & Museum` (`Culture`, `Museum`)
  - `Nature & Natural attraction` (`Nature`, `Natural attraction`)
  - Every other canonical category (or non-empty custom category) on its own.
  - Uncategorized (`General` / null / whitespace) POIs are exempt from C7, matching their exemption from `γ` discount.
- Personalized cap `N` per diversity group:
  - `N = 2` if any canonical category of the group is in `LovedCategories` (`PersonalParams.LovedCategories` /
    `GenerationInput.LovedCategories`).
  - `N = 1` otherwise.
- Mandatory stops (user-selected or user-added) are exempt: they never count toward or against C7.
- Food & Drink (`PoiCategoryNames.IsFoodAndDrink`) and rest stops (`ItineraryScheduleEvaluator.IsRestOnlyCandidate`) are
  out of scope and exempt from C7.
- C7 applies in both `WeightedUtility` and `Lexicographic` objective modes without making `Lexicographic` depend on
  weighted objective inputs.

### D2. Fallback ladder and provenance

To ensure C7 never produces an empty itinerary or drops all optional stops when optional stops are feasible:

1. Run CSP with `DiversityCapLevel.Personalized` (loved = 2, other = 1).
2. If no feasible schedule is found, OR the schedule has zero optional stops while C7 pruned candidates:
   rerun with `DiversityCapLevel.Relaxed` (all caps +1: loved = 3, other = 2).
3. If still no feasible schedule or zero optional stops while C7 pruned candidates:
   rerun with `DiversityCapLevel.Off` (C7 disabled).
4. If even `Off` yields zero optional stops (no optional stop was feasible regardless of C7), preserve the
   `Personalized` (or earliest feasible) schedule and its cap level.
5. Fallback reruns share the remaining `MaxNodes` / `WeightedMaxNodes` and `TimeLimitMilliseconds` budgets, mirroring
   the existing relaxed rest-reserve search.
6. Record the applied level (`Personalized | Relaxed | Off`) in `CspStatistics.DiversityCapLevel`, in
   `SchedulingProvenance.DiversityCapLevel`, and in the `SchedulingSolverOutcome` diagnostic tag
   `csp.diversity_cap_level`.

### D3. Diminishing-return tuning (`GammaLoved`)

- Change `SchedulingGeneration:Personalization:GammaLoved` in `src/TripMate.Api/appsettings.json` (and code default in
  `PersonalizationOptions`) from `0.9` to `0.75`.
- Keep `GammaDefault = 0.7`.

### D4. Midday shade window (`TimeFit.MiddayEnd`)

- Extend `SchedulingGeneration:TimeFit:MiddayEnd` from `14:30:00` to `16:00:00` in `src/TripMate.Api/appsettings.json`
  and align the default in `TimeFitOptions`.
- Keep midday factors unchanged: outdoor `0.70`, mixed `0.85`, indoor unaffected.

### D5. Out of scope

- Meal-time logic.
- New POI categories or sub-types (e.g., pagoda vs museum).
- AI ranking model/service changes.
- Behavior-learned `γ`.
- Web/Mobile client changes.
- Database migrations (existing `planning.Itineraries` provenance columns remain unchanged).

## Solver invariants and acceptance criteria

- **AC1 (Assignment + ForwardCheck):** C7 is enforced both at assignment time (with C1–C4) and inside `ForwardCheck`
  (removing optional nodes whose group has reached its cap from child domains).
- **AC2 (Initial incumbents & time-limit fallback):** `GreedyWeightedIncumbent`, the R1a heuristic incumbent, GLS
  `Polish`, `TimeLimitFallback`, and final candidate selection (`FinalCandidatesToValidate`) must never return a
  C7-violating schedule at the `Personalized` or `Relaxed` level.
- **AC3 (Da Nang repro):** With a mandatory Nature POI, 6 interests (`Beach`, `Culture`, `Heritage`, `History`, `Museum`,
  `Nature`), 5 nearby `Culture` POIs (base ~0.8), 1 `Museum`, 1 `Beach`, and 1 `Nature` POI (base ~0.45), 6 h window,
  Moderate pace: at most 2 optional stops in `Culture & Museum` and at least 1 stop from another group, in both
  `WeightedUtility` and `Lexicographic` modes.
- **AC4 (Non-loved group):** At most 1 optional stop per non-loved group at `Personalized`.
- **AC5 (Mandatory exemption):** 3 mandatory Culture POIs + loved Culture keeps all 3 mandatory stops and adds at most 2
  optional Culture stops.
- **AC6 (Fallback ladder):** A Culture-only catalogue where `Personalized` is infeasible or yields 0 optional stops
  falls back to `Relaxed` or `Off` and produces a non-empty schedule with the corresponding `DiversityCapLevel`; normal
  catalogues stay at `Personalized`.
- **AC7 (Food & rest exemption):** Food & Drink and rest stops are never counted toward or blocked by C7.
- **AC8 (TimeFit & options):** An un-sheltered outdoor POI at 15:30 receives the midday penalty factor; at 16:30 it does
  not. `GammaLoved = 0.75` and `MiddayEnd = 16:00` bind cleanly from `appsettings.json`.
- **AC9 (Downstream callers):** `ItineraryVersionService` (regenerate, stop edit, anchored reroute) and rerouting
  continue working cleanly; user-added stops are mandatory and therefore exempt from C7.

## Addendum (2026-12-05): Per-category repeat limits for the 10-category POI taxonomy

After evaluating the 10-category POI taxonomy (`Adventure`, `Architecture`, `Beach`, `Food & Drink`, `Heritage`,
`History`, `Museum`, `Nature`, `Relaxation`, `Shopping`) on `TripMate_NewTaxonomy_20261205` with repeat-penalty tuning
alone (`0.9/0.7`, `0.75/0.6`, `0.6/0.5`), narrow-radius pagoda clustering (S5) and single-interest bridge repetition (S7)
still required hard per-group limits. Decisions updated on 2026-12-05:

1. **Configurable per-group limits (`SchedulingGeneration:DiversityCaps`, D1):**
   - `DefaultLoved = 2`, `DefaultOther = 1`.
   - `GroupOverrides`: `Heritage`, `Beach`, and `Relaxation` are capped at **1** whether loved or not (`Loved = 1`, `Other = 1`).
   - All limits are validated at startup via `SchedulingGenerationOptionsValidator` (any limit `< 1` fails startup).
   - Code defaults in `DiversityCapOptions` match `appsettings.json`.
2. **Mandatory stop quota accounting (D2 refinement):**
   - Mandatory stops are never dropped or blocked by C7, and they count toward their diversity group's quota
     (`optionalAllowance = max(0, cap + bonus - mandatoryCountInGroup)`). For example, 2 mandatory `Heritage` pagodas
     are both kept while 0 extra auto-selected `Heritage` stops are added.
   - The fallback ladder (`Personalized → Relaxed → Off`, D3) still guarantees C7 never produces an empty itinerary, and
     only escalates on zero optional stops when at least one optional candidate still has a positive cap allowance.
   - `Food & Drink`, rest stops, and `General` remain exempt.
3. **Diversity groups (D4):**
   - `PoiCategoryNames.AllCanonical` adds `Adventure`, `Architecture`, `Heritage`, `History`, `Relaxation`, `Shopping`.
   - Merged groups: `Nature` + `Natural attraction` (`NatureGroup`), `Adventure` + `Theme park` + `Water park`
     (`AdventureGroup`), and legacy `Culture` + `Museum` (`CulturalGroup`, for old data only).
   - `Heritage`, `History`, `Architecture`, and `Museum` are 4 distinct diversity groups and never merge.
4. **Interest-to-category mapping & repeat penalty (D5, D6):**
   - `SchedulingGeneration:Personalization:TagToCategory` maps the 11 sightseeing interests to both new and legacy
     canonical categories while preserving existing keys.
   - `SchedulingGeneration:Personalization:GammaDefault` is lowered from `0.7` to `0.6` (`GammaLoved` stays `0.75`).
   - `PersonalizationFeatureBuilder` scoring remains unchanged (D7); `TimeFit:MiddayEnd = 16:00:00` is retained from
     2026-12-04.
