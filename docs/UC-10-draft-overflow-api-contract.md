# UC-10 draft overflow Backend API contract — over-time drafts, typed stays, "New" places

Status: **implemented on `feature/phuctv-uc10-draft-overflow`, not merged.** Authority:
`specs/UC-10-draft-overflow-spec.md`. For Capstone_FE and Capstone_Mobile. JSON is camelCase and enums are strings.

## What changes for clients

| Area | Change |
| --- | --- |
| `POST /api/v1/scheduling-requests` | Chosen places that need more time than the window now give a **draft** (`201`) instead of `422`. |
| `GET /api/v1/itineraries/{id}` (and every endpoint that returns the itinerary detail) | New `overflow` object; each item has `isStayCustom` and `addedByFill`. |
| `PUT /api/v1/itineraries/{id}/items` | Each stop may carry `stayMinutes`. Edits may run until midnight (no 16-hour cap). Spare time after a time-freeing edit is filled with "New" places. |
| `POST /api/v1/itineraries/{id}/accept` | Unchanged: a draft that returns late can be accepted. |
| `POST /api/v1/itineraries/{id}/fill-prompt/close` | New, `204`: the traveler answered the spare-time prompt; `kind=Fill` offers nothing more until an edit frees time or the draft is regenerated. |
| `GET /api/v1/points-of-interest/search` | `latitude` + `longitude` without `radiusKm` is allowed for everyone. |

Clients that send none of the new fields keep working; the only visible difference is that an over-time create now
succeeds with a draft.

## Deploy order

`database/migrations/20261212_uc10_draft_overflow.sql` adds:

- `planning.ItineraryItems.is_stay_custom BIT NOT NULL DEFAULT 0`
- `planning.ItineraryItems.added_by_fill BIT NOT NULL DEFAULT 0`
- `planning.SchedulingRequests.fill_dismissed_poi_ids_json NVARCHAR(MAX) NULL`

It must be applied on Azure **before** the BE code deploys. Additive and rerunnable; existing rows get `0` / `NULL`.
Rollback: `database/migrations/rollback/20261212_uc10_draft_overflow.sql` (roll the application back first).

`database/migrations/20261214_uc10_fill_prompt_closed.sql` adds
`planning.SchedulingRequests.fill_prompt_closed BIT NOT NULL DEFAULT 0` (the fill prompt was answered). Apply it before
the BE code deploys; existing rows get `0`. Rollback: `database/migrations/rollback/20261214_uc10_fill_prompt_closed.sql`.

## Create: over-time draft

Body, headers and validation are unchanged.

1. The plan is made as before. If it fits the window, nothing changes.
2. If the chosen places (`mandatoryPoiIds`) do not fit **only because of time**, the planner schedules them alone (no
   suggested places) with the window stretched to **24:00 local time of the starting day**, and saves that draft.
3. If even 24:00 is too early, the fewest chosen places are left out (among equal options, the plan that returns
   earliest). They stay in the request's `mandatoryPoiIds` and are listed in `overflow.unplacedPoiIds`.
4. If a draft that left places out still ends at least 60 minutes before the window ends, "New" places are added
   along the route (see "New places").
5. Any other reason still answers `422 planning.constraints_infeasible` as today: a chosen place that is unavailable or a
   hotel, no road, closed all day, over budget or of unknown cost with a budget.
6. `allowShorterVisits` is never turned on by the planner.

The create response body is unchanged. Load the itinerary detail to read `overflow`.

## Itinerary detail

New top-level field (always present when the itinerary belongs to a scheduling request; absent otherwise):

```json
"overflow": {
  "windowEndUtc": "2026-12-12T07:00:00+00:00",
  "plannedReturnUtc": "2026-12-12T11:15:00+00:00",
  "lateMinutes": 255,
  "unplacedPoiIds": [3801]
}
```

| Field | Meaning |
| --- | --- |
| `windowEndUtc` | `startAt + availableMinutes` of the request. |
| `plannedReturnUtc` | `validTo` of the itinerary (return to the end point, with the final buffer). |
| `lateMinutes` | Minutes `plannedReturnUtc` is after `windowEndUtc`; `0` when on time. |
| `unplacedPoiIds` | Chosen places (`mandatoryPoiIds`) that are not in this itinerary. |

It is computed when read, never stored. No `overflow` (an old server) means on time.

New fields on each item:

| Field | Meaning |
| --- | --- |
| `isStayCustom` | The traveler typed this stay (`stayDurationMinutes`). It is never shortened. `isDurationCompressed` is `false` for it. |
| `addedByFill` | The system added this place to fill spare time. Show the "New" label while the itinerary is a draft. |

## `PUT /api/v1/itineraries/{id}/items`

Each element of `stops` accepts an optional `stayMinutes`:

```json
{ "stops": [ { "poiId": 3801, "transportModeToNext": "Motorbike", "stayMinutes": 45 }, { "poiId": 4641 } ] }
```

- `stayMinutes`: integer **15–600**; outside → `400` validation error ("Stay between 15 and 600 minutes at each stop.").
  Omitted → the place's usual stay, as before.
- A typed stay is used exactly and never compressed; the item comes back with `isStayCustom: true`. A typed stay is
  **not** remembered by later edits on its own: send `stayMinutes` again for every stop whose item has
  `isStayCustom: true`. Regenerate keeps typed stays by itself.
- When the stops need more than the window, the itinerary is extended as before, now up to **24:00 local** of the
  starting day (no 16-hour cap). Past 24:00 the answer is the existing `422 itinerary.stop_infeasible`
  (`reason: ExceedsEndTime`, `overflowMinutes: null`).
- `Idempotency-Key`: the request hash changes only when `stayMinutes` is sent; ids-only and mode-only payloads hash as
  before.

### Opt-in spare-time suggestions (`GET /api/v1/itineraries/{id}/suggestions?kind=Fill`)

Creating or editing an itinerary no longer auto-inserts corridor places into saved versions. Instead, when a `Draft`
itinerary ends at least 60 minutes before `windowEndUtc` (`lateMinutes == 0`):

1. Client calls `GET /api/v1/itineraries/{id}/suggestions?kind=Fill`.
2. Backend computes `spareMinutes = windowEndUtc - plannedReturnUtc` and runs read-only corridor fill simulation:
   - Candidates lie within **2 km** of a leg of the route (`SchedulingGeneration:FillCorridorKm`).
   - Ordered by the detour each place adds anywhere on the route (half-kilometre steps), then by traveler preferences &
     behavior, so a long first leg cannot fill every slot with places near the start. Honoring `SchedulingGeneration:DiversityCaps` against all existing stops in the itinerary (including mandatory stops, so e.g. at most 1 `Beach` is suggested and no `Heritage` is suggested when 2 mandatory temples are already present).
   - Excludes hotels, food & drink, stops already in the itinerary, mandatory POIs, and `fillDismissedPoiIds`.
3. Returns `ItinerarySuggestionsDto` with `spareMinutes` and up to 5 fitting items, each carrying `insertIndex` and `stayDurationMinutes`.
   It also returns `travelPace` (`Relaxed` / `Moderate` / `Fast`, `Moderate` when the profile has none),
   `paceStopLimit` (places per day the planner allows for that pace) and `paceStopCount` (sightseeing places already
   planned; food stops do not count). When `paceStopCount >= paceStopLimit` the client says the day is already full for
   the pace before offering more places.
4. Client prompts the traveler to confirm which suggested POIs to add, then calls `PUT /api/v1/itineraries/{id}/items`.
   It asks **once per draft**: after the traveler adds places or declines, the client calls
   `POST /api/v1/itineraries/{id}/fill-prompt/close` (`204`, owner only). The answer is kept on the scheduling request
   (`planning.SchedulingRequests.fill_prompt_closed`), so `kind=Fill` then returns no items (still `spareMinutes` and the
   pace fields) on every device and tab. The backend opens the prompt again after an edit that freed time (a stay
   shorter than before, or removing a place the traveler chose) and after `regenerate`, never after adding places.

`PUT /api/v1/itineraries/{id}/items` keeps the source version's `provenance` when the places that were already there stay
in the same order (places added or removed, stays changed); only a changed order is saved as `manual_order`.

## Accept

No change: `POST /api/v1/itineraries/{id}/accept` does not check the time, so a draft with `lateMinutes > 0` is accepted.

## `GET /api/v1/points-of-interest/search`

`latitude` and `longitude` must come together. With both and no `radiusKm` the results are ordered nearest first with no
distance limit, for every user (before: favorites only). `radiusKm` without a location is a `400`. New message for both
cases: "Latitude and longitude must be supplied together, and radiusKm needs both."

## Not changed

- `POST /api/v1/scheduling-requests/preview`: its "return later" and "start earlier" options still stay within 16 hours.
- Multi-day trips (1b) and food places in the fill are out of scope.
