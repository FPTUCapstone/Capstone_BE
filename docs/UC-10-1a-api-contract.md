# UC-10 phase 1a Backend API contract — flexible trip planning and plan preview

Status: **merged to `develop` (PR #310).** Authority:
`specs/UC-10-trip-planning-phase1-spec.md`, `plans/UC-10-trip-planning-1a-plan.md`. For Capstone_FE and
Capstone_Mobile. JSON is camelCase and enums are strings.

## What changes for clients

| Area | Change |
| --- | --- |
| `POST /api/v1/scheduling-requests` | Two new optional body fields: `allowShorterVisits`, `lunchBreak`. A radius rule that is now explicit (below). |
| `POST /api/v1/scheduling-requests/preview` | **New.** Says whether the chosen places fit and which changes make them fit. |
| Itinerary items | A new kind of rest item: the lunch break. |

Clients that do not send the new fields behave exactly as before.

## Deploy order

`database/migrations/20261210_add_scheduling_request_flexibility.sql` adds `allow_shorter_visits` and `lunch_break` (both
`BIT NOT NULL DEFAULT 0`) to `planning.SchedulingRequests`. It must be applied on Azure **before** the BE code deploys.
It is additive and rerunnable; existing rows get `0`.

## `POST /api/v1/scheduling-requests` (create)

Auth, headers, validation and errors are unchanged (`Idempotency-Key` required; Traveler only). New optional body fields:

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `allowShorterVisits` | boolean | `false` | The planner may shorten visits of the chosen places, only as much as needed, to make them fit. |
| `lunchBreak` | boolean | `false` | The plan keeps a lunch break, see "Lunch break". |

- Both are stored on the request, so editing and regenerating the itinerary keep using them.
- The idempotency request hash is unchanged while both are `false`; it changes only when one is `true`. An old client
  that retries with the same key gets the same replay as before. The same key with a different value for either field is
  `409 planning.idempotency_key_payload_mismatch`.

### Radius rule

`searchRadiusKm` limits only the places the system **suggests**. A place in `mandatoryPoiIds` is never dropped for being
too far; it is routed like any other. If the road to it does not exist or it does not fit, create answers `422`.

## `POST /api/v1/scheduling-requests/preview`

Whether the places the traveler chose fit, and which changes make them fit. Saves nothing (no request, no itinerary),
makes no AI call (no ranking, no explanation) and does not touch the 15-second create spacing or the 3-per-minute create
limit. Suggested places are not loaded: only the chosen places and the end place are judged.

### Auth and limits

| | |
| --- | --- |
| Auth | `Authorization: Bearer <traveler token>`. Traveler role only (`401` not signed in, `403` other roles). |
| `Idempotency-Key` | Not needed. |
| Rate limit | 20 calls per minute per user (fixed window). The 21st call in the window is `429` with a `ProblemDetails` body. |

### Request

The **same body as create**, with the same validation, so a request the preview accepts is not refused for its shape when
created. Fields: `startAt`, `timeZoneId`, `startLatitude`, `startLongitude`, `explorationLatitude`,
`explorationLongitude`, `endPoiId`, `returnToStart`, `availableMinutes`, `transportMode`, `searchRadiusKm`, `budgetVnd`,
`mandatoryPoiIds`, `restPreference`, `startLocationName`, `allowShorterVisits`, `lunchBreak`.

Validation that matters here (`400` with `ValidationProblemDetails`):

- `mandatoryPoiIds`: at most 6, distinct, each a positive id.
- `availableMinutes`: 60 to 960.
- `budgetVnd`: when present, greater than 0, at most two decimals, at most 9,999,999,999.99.
- `startAt`: not in the past in `timeZoneId` (no grace).
- Exactly one of `endPoiId` and `returnToStart = true`.

### Response `200`

```json
{
  "feasible": false,
  "requiredMinutes": 630,
  "options": [
    {
      "kind": "EndLater",
      "startAtUtc": "2026-11-10T01:00:00+00:00",
      "availableMinutes": 630,
      "mandatoryPoiIds": [1, 2, 3],
      "allowShorterVisits": false,
      "budgetVnd": 800000,
      "endAtUtc": "2026-11-10T11:25:00+00:00",
      "shortenedVisits": [],
      "droppedPoiIds": []
    }
  ],
  "blockedPlaces": [
    { "poiId": 9, "poiName": "Wednesday only", "reason": "ClosedThatDay", "closesAt": null }
  ]
}
```

| Field | Type | Meaning |
| --- | --- | --- |
| `feasible` | boolean | `true`: create as sent will succeed (shortening included when `allowShorterVisits` is on); `options` and `blockedPlaces` are empty. |
| `requiredMinutes` | int or null | The window all chosen places need, rounded up to 15 minutes. **Display only.** `null` when they already fit, and when more time alone does not make them fit. |
| `options` | array | The changes that make the places fit, in the order below. Can be empty when nothing works. |
| `blockedPlaces` | array | Chosen places that cannot be planned (see reasons). |

`options[]`:

| Field | Type | Meaning |
| --- | --- | --- |
| `kind` | string | `ShorterVisits`, `EndLater`, `StartEarlier`, `DropPlaces`, `IncreaseBudget`. Offered in this order; `DropPlaces` may appear up to 3 times (the fewest places to drop, earliest return first). |
| `startAtUtc` | ISO instant | Send back as `startAt`. |
| `availableMinutes` | int | Send back as `availableMinutes`. |
| `mandatoryPoiIds` | long[] | Send back as `mandatoryPoiIds`. |
| `allowShorterVisits` | boolean | Send back as `allowShorterVisits`. `true` for `ShorterVisits`, and for every option when the request already had it on. |
| `budgetVnd` | number or null | Send back as `budgetVnd`. Changed only by `IncreaseBudget` (the total cost of the places). Offered only when the request has a budget and every place has a known cost. |
| `endAtUtc` | ISO instant | Display only. See "Window end". |
| `shortenedVisits` | array | `ShorterVisits` only (otherwise `[]`): `{ "poiId", "fromMinutes", "toMinutes" }` for each visit that gets shorter. Display only. |
| `droppedPoiIds` | long[] | Display only. `DropPlaces`: the places left out. Places that were not available (below) are listed here on every option, and are already absent from `mandatoryPoiIds`. |

`blockedPlaces[]`: `{ "poiId", "poiName", "reason", "closesAt" }`.

- `poiName` is **empty** for a place that is not public (inactive) or does not exist. Show a generic label.
- `closesAt` is a local time of day (`"HH:mm:ss"`, in `timeZoneId`) and is non-null only for `ClosedAtArrival`.

| `reason` | Meaning | `closesAt` |
| --- | --- | --- |
| `Inactive` | Not active, not verified, no source, or unknown id. | null |
| `NoOpeningHours` | The place has no usable opening hours. | null |
| `Accommodation` | Hotels and stays can only be the start point. | null |
| `ClosedThatDay` | The place has no opening hours at all on the weekday of the planned arrival. **Preview only**: other endpoints never return it. | null |
| `ClosedAtArrival` | The place closes before the traveler would be done there. | closing time of that day |
| `ExceedsEndTime` | Does not fit the window even alone with the longest window. | null |
| `ExceedsBudget` | Costs more than the budget. | null |
| `UnknownCost` | A budget is set and the place has no cost. | null |
| `Unreachable` | No road between the start, the place and the end. If the **end point** is unreachable, every place shows as `Unreachable`. | null |

`OutsideRadius` is never returned here (chosen places ignore the radius). `blockedPlaces` lists two kinds of places: places that
cannot be planned at all (`Inactive`, `NoOpeningHours`, `Accommodation`, `ClosedThatDay`, `Unreachable`, ...), which are listed whenever
any chosen place is like that, even when the remaining places fit (then `feasible = false` and a `DropPlaces` option removes them);
and, when the places cannot fit together even with the longest window, the places that explain why. Places that fit are not listed.

When every chosen place is unavailable: `feasible = false`, `options = []`, `blockedPlaces` lists them. With no chosen
places: `feasible = true`.

### Using an option

- Create with the option's `startAtUtc`, `availableMinutes`, `mandatoryPoiIds`, `allowShorterVisits` and `budgetVnd`
  **verbatim**, and the rest of the request unchanged. **Do not round or recompute them**: the offer holds for those exact
  values.
- Promise: every offered option succeeds on create. If create still answers `422 planning.constraints_infeasible`
  (places or opening hours changed in between), **call the preview again** and show the new offers.
- `StartEarlier` is never earlier than 05:00 and keeps a **15-minute margin from now**, so it is still valid when the
  traveler taps it. Create refuses a start in the past.
- `requiredMinutes` is display-only and can differ slightly from the `EndLater` option's `availableMinutes` because of
  rounding. Send the option's value.
- Call the preview **before the first create**. A create starts the 15-second spacing between fresh creates; the preview
  does not count against it.

### Window end

`endAtUtc` is when the trial plan, built from the **chosen places only**, gets back. A created plan may also hold
suggested places and so end later, up to `startAtUtc + availableMinutes`. Clients should show the end of the window
(`startAtUtc + availableMinutes`) as the return time, not `endAtUtc`.

### Preview errors

| HTTP | `errorCode` | When |
| ---: | --- | --- |
| 400 | — | Validation (see above). |
| 401 / 403 | — | Not signed in / not a Traveler. |
| 422 | `planning.constraints_infeasible` | The end place is unavailable, or public transit is not supported. |
| 429 | — | More than 20 calls a minute. |
| 503 | `planning.routing_provider_unavailable` | The routing provider failed. Retry. |

## Lunch break

With `lunchBreak = true`, a plan that starts at or before 11:30 and whose window reaches 13:30 on the same day gets a
lunch break:

- an item of kind `Rest` (field name below), **no place** (`poiId` null), `stayDurationMinutes = 45`;
- only **between two visits**, never after the last one; it starts when the previous visit ends, not before 11:00, and
  not after 13:00;
- `recommendationReason` is `"Nghỉ ăn trưa"`. The solver's internal code is `Lunch break`, translated before the plan is
  saved or returned, like the other rest items (`Điểm nghỉ gợi ý`, `Nghỉ tự do`).
- A food-and-drink visit that touches 11:00 to 14:00 counts as the traveler's own lunch.
- When a free rest that is due would push the next visit past the lunch hour, the lunch break takes the place of that rest.

Free and suggested rests are also only between two visits: no rest follows the last one.

## Buffer of a leg

Every leg, the first and the last included, has spare minutes after the drive: `0` when both points are the same place,
at most `5` under one kilometre, otherwise the configured buffer (`CSP.BufferTimeMinutes`). Creating, editing and
regenerating use the same value. No field carries it: a client shows it as next arrival − departure − travel minutes
(that gap also holds a wait for opening time, if any).

The field that holds the kind has a different name per response (same values, `Visit` and `Rest`):

| Response | Field |
| --- | --- |
| `POST /api/v1/scheduling-requests` (create) | `items[].itemKind` |
| `GET /api/v1/itineraries/{id}`, and the itinerary returned by `POST .../regenerate` and `PUT .../items` | `items[].kind` |

Clients need a mapping (label and icon) for this item, and must not assume a rest item has a place. The AI explanation
text for it may still read as generic free time.
