# UC-10 phase 2: notable places in the ranking, weight 0 against 0.05 (2026-12-15)

Spec: `specs/UC-10-phase2-pace-duration-notable-spec.md` (B1, AC-B1.3). One day of 8 hours planned by the shipped WeightedUtility solver, one run per persona and pace, with the ranking's `NotableWeight` set to 0 and to the proposed value; nothing else differs.

## Method and limits

- Corpus: `NotableCorpus`, the simulated 54-place city (`LookAlikeCityFactory`) with 4 places tagged "Nổi bật" (ids 3, 11, 24, 37, 7.4%). Positions, scores and durations are synthetic.
- Personas: the four of the Da Nang fixture that have a traveler profile (the profile-less default is left out); paces Relaxed, Moderate, Fast.
- An optional stop is interest-matched when one of its tags is one of the persona's interests (production normalization).
- The ranking runs without the AI provider and without behavior history.

## Result

| Measure | Weight 0 | Proposed |
| --- | --- | --- |
| Notable stops / optional stops | 0 / 38 (0.0 %) | 1 / 38 (2.6 %) |
| Mean stops, Relaxed | 2.50 | 2.50 |
| Mean stops, Moderate | 3.50 | 3.50 |
| Mean stops, Fast | 3.50 | 3.50 |

Interest-matched optional stops per persona (all paces):

| Persona | Weight 0 | Proposed |
| --- | --- | --- |
| ActiveExplorerFast | 8 | 8 |
| CultureEnthusiast | 3 | 3 |
| FoodLoverRelaxed | 3 | 3 |
| ScenicPhotography | 8 | 8 |

## Verdict

- Notable share of visited optional stops rises: yes.
- Interest-matched optional stops do not drop for any persona: yes.
- Mean stops per pace not worse than weight 0: yes. (The Moderate and Fast targets of ADR-002 D2 are already missed at weight 0 because of the diversity caps; this check only shows the notable weight does not make it worse.)

**Pass (AC-B1.3).** The weight may be proposed for `appsettings.json`, in its own change, once the notable group is under 10% of the plannable places (AC-B3.1).

## Every run

| Persona | Pace | Weight | Stops | Optional | Notable | Interest-matched |
| --- | --- | --- | --- | --- | --- | --- |
| ActiveExplorerFast | Relaxed | 0 | 3 | 3 | 0 | 2 |
| ActiveExplorerFast | Relaxed | 0.05 | 3 | 3 | 0 | 2 |
| ActiveExplorerFast | Moderate | 0 | 4 | 4 | 0 | 3 |
| ActiveExplorerFast | Moderate | 0.05 | 4 | 4 | 0 | 3 |
| ActiveExplorerFast | Fast | 0 | 4 | 4 | 0 | 3 |
| ActiveExplorerFast | Fast | 0.05 | 4 | 4 | 0 | 3 |
| CultureEnthusiast | Relaxed | 0 | 2 | 2 | 0 | 1 |
| CultureEnthusiast | Relaxed | 0.05 | 2 | 2 | 0 | 1 |
| CultureEnthusiast | Moderate | 0 | 3 | 3 | 0 | 1 |
| CultureEnthusiast | Moderate | 0.05 | 3 | 3 | 0 | 1 |
| CultureEnthusiast | Fast | 0 | 3 | 3 | 0 | 1 |
| CultureEnthusiast | Fast | 0.05 | 3 | 3 | 0 | 1 |
| FoodLoverRelaxed | Relaxed | 0 | 2 | 2 | 0 | 1 |
| FoodLoverRelaxed | Relaxed | 0.05 | 2 | 2 | 0 | 1 |
| FoodLoverRelaxed | Moderate | 0 | 3 | 3 | 0 | 1 |
| FoodLoverRelaxed | Moderate | 0.05 | 3 | 3 | 0 | 1 |
| FoodLoverRelaxed | Fast | 0 | 3 | 3 | 0 | 1 |
| FoodLoverRelaxed | Fast | 0.05 | 3 | 3 | 1 | 1 |
| ScenicPhotography | Relaxed | 0 | 3 | 3 | 0 | 2 |
| ScenicPhotography | Relaxed | 0.05 | 3 | 3 | 0 | 2 |
| ScenicPhotography | Moderate | 0 | 4 | 4 | 0 | 3 |
| ScenicPhotography | Moderate | 0.05 | 4 | 4 | 0 | 3 |
| ScenicPhotography | Fast | 0 | 4 | 4 | 0 | 3 |
| ScenicPhotography | Fast | 0.05 | 4 | 4 | 0 | 3 |
