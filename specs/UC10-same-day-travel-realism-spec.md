# UC-10 · Same-day plans, realistic travel time and clearer refusals

Status: **approved by the project owner on 22/12/2026.** The owner asked for the fixes proposed in the workspace note
`CSP_FIXES_HANDOFF.md` and delegated the product decisions below to "what fits real travel and what travelers expect".
Source: `TRIPMATE_CSP_REDESIGN_EDGE_CASES.md` (09/12), re-checked against `develop` `f240bd5b`. No Jira ticket yet.

## 1. Scope

Backend scheduling (UC-10 create, preview, regenerate, adjust, trip days). Web and Mobile get a small companion change
for the two new preview fields (§3.5). No database change.

Out of scope, kept for follow-ups: number of travelers, pace per request, opening-hours confidence and places without
hours, a walking leg limit, weather at planning time, lunch at a restaurant, split or overnight opening hours, public
holidays, a "change date" offer.

## 2. Decisions

| # | Decision |
|---|---|
| D1 | A window of at most 16 hours (`SchedulingRequest.MaxNewTripMinutes`) plans every stop on the local date it starts. A stop never waits for the next morning. Longer legacy windows (up to 72 h) keep the 7-day lookahead. |
| D2 | The transition and final return buffers depend on the transport mode. The base stays the admin `BufferTimeMinutes` (or `TransitionBufferMinutes`). Walking uses at most `WalkingBufferMinutes` (5): no parking. A car adds `CarParkingExtraMinutes` (5): parking is harder than for a motorbike. Defaults in code keep today's behaviour; `appsettings.json` turns both on. |
| D3 | Rush hour: a motorbike or car leg that departs inside a configured period takes `ceil(road minutes × factor)`. `appsettings.json`: Monday to Friday 07:00–08:30 ×1.25 and 16:30–19:00 ×1.35. Disabled in code by default. The stored `TravelDurationToNextMinutes` stays the road time (the CSP objective checks it); the delay shows in the arrival times, like the buffer. |
| D4 | A place the traveler chose may have no known price while a budget is set. It is planned, its price is not added to the total, and clients already show "Chưa có giá". A place the system suggests without a price is still left out when a budget is set. Trips behave the same. |
| D5 | Preview: a place blocked as `ClosedThatDay` lists the days it opens (`openDays`, 0 = Sunday). A new offer `StartLater` keeps the window length and starts later, in 30-minute steps, until the plan fits; the window must end by 23:59 of the same day. |
| D6 | When no place was chosen and no plan fits, the message names the reason instead of "Các địa điểm đã chọn không vừa…": every nearby place is closed during the window (with the hours they open that day), the budget is below the cheapest known ticket, or the window is too short for even the nearest place. Otherwise a neutral sentence. |

## 3. Behaviour

### 3.1 Same day (D1)

- `ItineraryScheduleEvaluator.AlignToOpeningHours` gains an overload taking the `GenerationInput`; it looks ahead 0 days
  when `input.AvailableMinutes <= MaxNewTripMinutes`, else 7. The 3-argument overload keeps the 7-day lookahead.
- `RoutingContext.BuildWindows` builds one day window for such an input, so the CSP model and the evaluator agree.
- `GeneratedItineraryInvariantValidator` aligns with the same overload.
- A return leg may still end after midnight; only stops are bound to the start date.

### 3.2 Buffers (D2)

- `SchedulingGenerationOptions.WalkingBufferMinutes` (`int?`, null = off) and `CarParkingExtraMinutes` (`int`, 0).
- `SchedulingGenerationOptions.ForTransportMode(mode)` returns a copy whose `TransitionBufferMinutes` and
  `FinalReturnBufferMinutes` are already adjusted; every solver, the evaluator and the validator read only those two.
- `EffectiveSchedulingSettings.ResolveAsync` applies it after the admin buffer. Create, preview, regenerate/adjust and
  trip planning all resolve their options there.
- One `Copy()` used by `ForTrialRuns`, `ForTransportMode` and the admin override, so a new option cannot be forgotten.

### 3.3 Rush hour (D3)

```json
"Traffic": {
  "Enabled": true,
  "Periods": [
    { "Days": [ 1, 2, 3, 4, 5 ], "From": "07:00", "To": "08:30", "Factor": 1.25 },
    { "Days": [ 1, 2, 3, 4, 5 ], "From": "16:30", "To": "19:00", "Factor": 1.35 }
  ]
}
```

- Motorbike and car only; walking is not slowed by traffic. There is no `Modes` setting: the configuration binder
  appends to a default array instead of replacing it.
- The factor is the largest of the periods that contain the local departure time of the leg (`From` inclusive, `To`
  exclusive). No period: 1.
- Applied by the evaluator on every leg it times (visit, rest place, the leg after a rest, the return) and by the
  validator through the same method. `RoutingContext` keeps road minutes: with factors ≥ 1 it stays an optimistic
  model, so pruning and "proved infeasible" remain sound; the evaluator decides.
- Validation: factor in [1, 3], `From < To`, days 0–6 and at least one.

### 3.4 Unknown price of a chosen place (D4)

Evaluator, validator, generation service, `OvertimeDraft`, `PlanFeasibilityAnalyzer` (no `UnknownCost` block; the budget
offer sums the known prices) and `TripPlanner`. `SchedulingMessages.ChosenPlaceWithoutCost` is removed.

### 3.5 Preview (D5)

- `BlockedPlace` gains `OpenDays` (`IReadOnlyList<int>?`, null unless the reason is `ClosedThatDay`).
- `PlanOptionKind.StartLater` is appended (enum serialized as a string). It is only tried when a chosen place opens after
  the start, and never past the latest of those openings, so a preview whose places are open all day runs no extra trial.
- Old Mobile builds read an unknown kind as `DropPlaces`; the Mobile companion change shows `StartLater` and skips unknown
  kinds. Web already skipped unknown kinds.

### 3.6 Messages (D6)

`ItineraryGenerationService` only, when `MandatoryPoiIds` is empty and no plan fits. Reasons in this order, from the
input and the matrix already fetched (no new routing call, no extra solver run):

1. No candidate can fit a visit inside the window on the start date → `NoPlaceOpenInWindow` with the earliest opening and
   the latest closing among the candidates that open that day, or `NoPlaceOpenThatDay`.
2. A budget is set and every candidate with a known price costs more → `BudgetBelowCheapest` with that price.
3. Even the nearest candidate (road + buffers + visit + return) needs more than the window → `WindowTooShort` with the
   minutes it needs, rounded up to 15.
4. Otherwise `NoFittingPlan`.

### 3.7 Tests and configuration

- The API integration factory pins `WalkingBufferMinutes` (empty), `CarParkingExtraMinutes` (0) and
  `Traffic:Enabled` (false), as it already pins `TimeFit:Version`, so the endpoint tests keep their planned times. Unit
  tests cover the realistic values.

## 4. Acceptance

- A 16 h request starting 20:00 never contains a stop dated the next day; a 48 h request still can.
- With the defaults in code, every existing test passes unchanged.
- Walking buffers are 5/5 and car buffers 15/20 with the `appsettings.json` values and the admin buffer at 10.
- A car leg departing 07:30 on a Tuesday takes 25 min instead of 20; the same leg on a Sunday takes 20. The plan passes
  the invariant validator and the CSP objective check.
- A chosen place without a price is planned with a budget; a suggested one is not.
- The preview offers `StartLater` when only an earlier-than-opening start blocks the places, and lists open days for a
  place closed that day.
- A request with no chosen place gets one of the four reasons of §3.6.
