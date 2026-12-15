# UC-10 phase 2 (A1): pace check, summary (2026-12-15)

Hand-written summary of the generated reports next to it. Spec: `specs/UC-10-phase2-pace-duration-notable-spec.md` (A1, AC-A1.1 and AC-A1.3).

## Verdict: off target (AC-A1.3 not met by the shipped configuration)

On the shipped `appsettings.json` (WeightedUtility, personalization `2026.3`) **Moderate and Fast give fewer stops per day than the D2 targets**; Relaxed is inside its target. This is not caused by the multi-day planner: the existing `weighted-gate` on current `develop` fails the same way.

| Run | Relaxed (2-4) | Moderate (4-6) | Fast (6-8) | Report |
| --- | --- | --- | --- | --- |
| `weighted-gate` as committed 2026-11-11 (node budget 50,000, RhoStops 0.6) | 3.00 | 5.00 | 6.00 | `UC-10-weighted-gate-2026-11-11-g5.md` |
| `weighted-gate` on current `develop`, shipped config | 2.25 | **2.50** | **3.25** | `UC-10-weighted-gate-2026-12-15-currentshipped.md` |
| same, per-day diversity caps lifted (`--set`) | 3.00 | 4.75 | 6.00 | `UC-10-weighted-gate-2026-12-15-nodiversitycaps.md` |
| `TripPlanner`, 3 days x 8 h, 54-place corpus, shipped | 2.47 | **3.27** | **3.40** | `UC-10-pace-check-2026-12-15-8h.md` |
| same, diversity caps lifted | 3.00 | 4.87 | 5.53 | `UC-10-pace-check-2026-12-15-8h-nodiversitycaps.md` |

Mean stops per day. The 12-hour trip (`...-12h.md`, report only: no D2 target) gives exactly the same stops as 8 hours, which also says the day window is not what limits a day.

## What limits a day

- The per-day diversity caps (`SchedulingGeneration:DiversityCaps`: 2 places per group a traveler loves, 1 otherwise, 1 for Heritage, Beach, Relaxation and Culture & Museum) stop a day before the pace does. Lifting them brings Relaxed and Moderate inside D2 and Fast to 5.5-6.0 stops. **Lifting them is not free**: in `UC-10-weighted-gate-2026-12-15-nodiversitycaps.md` the gate's latency check fails (c20 p95 304.4 ms against 300 ms; c40 p95 889.4 ms against 800 ms) and 144 of the 180 runs stop at the 300k node limit (shipped config: 0 of 180 do, c40 p95 151.6 ms). The main culprit is `GroupOverrides:Culture & Museum`, but lifting only that one already pushes c40 p95 to 830.8 ms (still above 800 ms); this single-group figure comes from the independent review's rerun and is not in a committed report. So a fix cannot just remove the caps; it has to be tuned against the latency limits (see the decision below).
- Not the cause (probed on the one-day gate with `--set`): `RhoOutdoor`, `RhoEffortPerHour`, `RhoStops`, `Mu`; visit length (a control run with every place at 60 minutes, the most common value on Azure, gives the same 3.3 and 3.4: `...-8h-sixty.md`).
- The caps arrived after the 2026-11-11 gate (`b653156b` per-category caps, `9c7b80b8` museums capped at 1 and node budget 300k). `ShippedPaceCalibrationTests` only asserts the Relaxed range, so nothing in CI caught the drift for Moderate and Fast.

## The harness is consistent with the gate

The new `TripPlanner` harness matches the gate approximately on the same Da Nang POI set: one day on the real Da Nang fixture gives Moderate 2.40 and Fast 3.20 (`...-8h-realoneday.md`) against the gate's 2.50 and 3.25. The small gap is expected: the harness runs 5 personas (the gate runs 4), uses a haversine matrix instead of the gate's fixture matrix, and opens every place 07:00-21:00 on all days. It is the same order of magnitude and the same ordering across paces, so the multi-day numbers are comparable evidence, not an artefact of the harness; they are not an exact reproduction.

## Limits of this evidence

- The corpus is `LookAlikeCityFactory` (54 simulated places, real names, synthetic positions and scores) with a haversine matrix, no AI ranking and no behaviour history. The real Da Nang fixture has 17 plannable places, too few for three days. It does not use Azure data.
- Every place is open on all seven days so that each day of the trip has the same candidates.
- No production trip was created.

## Decision for the project owner (not made here)

Changing `PaceParams` does not fix this (the pace parameters are not the limiter). Options: (a) accept the caps and move the D2 targets for Moderate and Fast; (b) relax the caps for Moderate and Fast (or raise them with the pace); (c) leave as is. Any of them is a separate change with its own gate run.

**Owner decision (2026-12-15): (c).** `DiversityCaps` and `PaceParams` stay as they are within phase 2. Relaxed meets D2 and PR-2 only scales visit minutes for Relaxed, so nothing in PR-2 to PR-5 is blocked. Tuning `DiversityCaps` against D2 (with the gate latency limits, c20 <= 300 ms and c40 <= 800 ms, measured) becomes a separate task/PR after phase 2.
