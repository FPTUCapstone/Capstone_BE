# UC-10 multi-day trips: Backend API contract

Status: **create and read (BE 2, #327) and changing and accepting a day (BE 3, #328) are merged into `develop`;
travel groups for a whole trip (BE 4) are on `feature/uc10-multi-day-trips-group`, not merged yet.
Behind the flag `Trips__Enabled` (off by default).** Authority: `specs/UC-10-multi-day-trips-spec.md`. For
Capstone_FE and Capstone_Mobile. JSON is camelCase and enums are strings. Traveler role only.

## What changes for clients

| Area | Change |
| --- | --- |
| `POST /api/v1/trips` | New. Creates a trip of 2 to 4 days. `404` while the flag is off. |
| `GET /api/v1/trips/{tripId}` | New. Reads a trip. Works with the flag off. |
| `GET /api/v1/itineraries` | Each row has `tripId`, `dayNo`, `dayCount`; a row of a trip day has the trip's title when it has one. New query `groupTrips=true`. |
| `GET /api/v1/itineraries/{id}` (and every endpoint returning the detail) | New `tripId`, `dayNo`, `dayCount`. |
| `POST /api/v1/travel-groups` | On a day of a trip the group covers the whole trip. New `409`. Response has `tripId`. |
| `POST /api/v1/travel-groups/join`, `GET /api/v1/travel-groups/{groupId}/members` | New `tripId`. |
| `GET /api/v1/travel-groups/conversations` | New `tripId`; `itineraryTitle` is the trip's title when it has one. |

Every day of a trip is a normal itinerary: view, edit, accept, regenerate and navigate it with the existing
itinerary endpoints. Clients that ignore the new fields keep working. The single-day create API is unchanged.

## Travel groups

No new endpoint. `tripId` is `null` for a group of a single-day itinerary, which behaves as before.

- **One group per trip.** Create it from any day with `POST /api/v1/travel-groups`; it covers every day. While the
  trip has an active group, creating another one returns `409` `travel_group.trip_already_grouped`, also when the
  owner left that group. Replaying the first request with its key returns the first group.
- **Members can read every day** (`GET /itineraries/{id}`, the itinerary list) and the trip
  (`GET /trips/{tripId}`, with the same content the owner sees, including the budget). `isOwner` is `false` on the
  trip and `canManage` is `false` on each day.
- **Only the owner changes the trip:** edit, regenerate and accept stay refused for members.
  A member who navigates a day of a trip still gets trip alerts, but no rerouting proposal is made for them,
  and accepting one returns `rerouting.not_found`. Groups of a single-day itinerary reroute as before.
- Chat and location sharing belong to the group, so there is one of each for the whole trip.
- **Leaving or being removed** ends access to every day, and ends the member's open navigation on any day of the trip.
- `itineraryId` in the group responses stays the day the group was created on.

## Changing and accepting a day

No new endpoint. These rules apply to itineraries with a `tripId`; single-day itineraries behave as before.

- **No place twice in a trip.** Regenerate, suggestions (`Food`, `Replace`, indoor, `Fill`), added rest places and
  rerouting proposals never offer a place another day holds. A cancelled day holds nothing. Before the last day,
  suggestions also leave out the place the trip ends at; the traveler may still add it.
- **Adding such a place** with `PUT /itineraries/{id}/items` returns `422` `trip.place_used_on_another_day` with
  `poiId` and `dayNo` (the day that has it) in the problem document; with several, the first in the sent order.
  Nothing is saved. A place the day already has can always be kept or reordered.
- A stop the traveler skipped on a finished day still belongs to that day, so it cannot be added to another day.
- **Removing a place the traveler chose** also removes it from the trip's chosen places, so it is not reported in
  `unplacedPlaces`. A rerouting that drops one does not: it then shows as unplaced.
- **Rerouting:** if another day took a proposed place after the proposal was made, accepting it returns the existing
  `409` `rerouting.proposal_infeasible`.
- **Regenerate** on a trip day that is completed, cancelled or already travelled returns `422`
  `itinerary.invalid_state`: a new version would free its places for other days. A day that cannot be on time with its
  chosen places is planned like on creation: an over-time draft (`overflow.lateMinutes` above 0), not a `422`.
- **Accept:** `POST /itineraries/{id}/accept` accepts the whole trip. Every other day whose current version is a draft
  becomes active too; active, completed and cancelled days are left as they are. If the called day is completed,
  cancelled or already travelled, it returns `422` `itinerary.invalid_state` and no day changes. Clients should reload
  the trip after accepting.

## Create a trip

`POST /api/v1/trips` with the header `Idempotency-Key: <guid>`.

```json
{
  "title": "Đà Nẵng 3 ngày",
  "startDate": "2026-12-21",
  "days": [ {}, { "startTime": "09:00", "endTime": "18:00" }, {} ],
  "timeZoneId": "Asia/Ho_Chi_Minh",
  "startLatitude": 16.0544,
  "startLongitude": 108.2022,
  "startLocationName": "Sân bay Đà Nẵng",
  "explorationLatitude": 16.0471,
  "explorationLongitude": 108.2068,
  "searchRadiusKm": 10,
  "endPoiId": null,
  "lodgingPoiId": 3801,
  "transportMode": "Motorbike",
  "budgetVnd": 2000000,
  "mandatoryPoiIds": [12, 40],
  "restPreference": "Auto",
  "allowShorterVisits": false,
  "lunchBreak": false
}
```

| Field | Rule |
| --- | --- |
| `days` | 2 to 4 entries. A day without hours runs 08:00 to 20:00. 1 to 16 hours, ending the same day. |
| `startDate` | Day 1 at its start time must not be in the past, judged in `timeZoneId`. |
| `lodgingPoiId` | Optional. An active hotel POI. Day 1 ends there, later days start there. Never a visit. |
| `endPoiId` | Optional. Where the last day ends. Without it the last day returns to the trip start. |
| `mandatoryPoiIds` | At most 6 per day of the trip, distinct. |
| `budgetVnd` | Optional, for the whole trip. |
| `title` | Optional, at most 200 characters. |

`201` returns the trip (below). One create counts as **one** generation for the rate limit (3 per minute, 15 s apart).
Sending the same key and body again returns the same trip without planning again. A temporary failure
(`503`) can be retried with the same key.

**Client timeout:** planning a 4-day trip is expected to take under 20 seconds but has not been measured on Railway.
Mobile's default receive timeout is 30 seconds; raise it for this call if the measurement says so.

**Day budget:** money is first held back for the chosen places of the remaining days; the rest is split evenly. A day
budget is never below `0.01`, so once the trip budget is used up, later days only receive free places.

## Trip response

```json
{
  "tripId": 7,
  "title": "Đà Nẵng 3 ngày",
  "startDate": "2026-12-21",
  "dayCount": 3,
  "timeZoneId": "Asia/Ho_Chi_Minh",
  "budgetVnd": 2000000,
  "lodging": { "poiId": 3801, "name": "Hotel" },
  "days": [
    {
      "dayNo": 1,
      "date": "2026-12-21",
      "itineraryId": 101,
      "schedulingRequestId": 201,
      "status": "Draft",
      "validFrom": "2026-12-21T01:00:00+00:00",
      "validTo": "2026-12-21T12:10:00+00:00",
      "lateMinutes": 10,
      "totalEstimatedCost": 150000,
      "stopCount": 5
    }
  ],
  "unplacedPlaces": [ { "poiId": 40, "name": "Bà Nà Hills" } ],
  "isOwner": true
}
```

- `isOwner` is `false` when a member of the trip's group reads it: show it read-only.
- `days` show the newest version of each day. `status` is `Completed` once the day's route was finished.
- `lateMinutes > 0` means the day is an over-time draft: its chosen places need more than its hours.
- `unplacedPlaces` are chosen places on no day, for example closed on every day of the trip.
- Spare time is never filled automatically. As for a single day, `GET /itineraries/{id}/suggestions?kind=Fill` offers
  places for it, never one that another day holds.

## Errors

The body is a problem document with `errorCode`; a failure of one day also has `dayNo` and a title starting with
`Day n:`.

| Status | `errorCode` | When |
| --- | --- | --- |
| 400 | (validation) | A field breaks a rule above, or the key is missing. |
| 403 | `trip.access_denied` | Reading another traveler's trip without being a member of its group. |
| 404 | (none) | `POST` while the flag is off. |
| 404 | `trip.not_found` | No such trip, or it was never completed. |
| 409 | `planning.idempotency_key_payload_mismatch` | Same key, different body. |
| 409 | `planning.generation_contended` | The database was busy. Retry with the same key. |
| 409 | `travel_group.trip_already_grouped` | Creating a second group for a trip that has an active one. |
| 422 | `trip.lodging_unavailable` | The lodging is missing, inactive, not a hotel, or also a chosen place. |
| 422 | `trip.place_used_on_another_day` | Adding to a day a place another day holds. |
| 422 | `planning.constraints_infeasible` | A chosen place cannot be used, the budget is too low, or a day has no place to visit. Nothing is saved; reduce the days or widen the radius. |
| 429 | `planning.generation_rate_limited`, `planning.generation_cooldown` | With `Retry-After`. |
| 503 | `planning.routing_provider_unavailable`, `planning.generation_temporarily_unavailable`, `planning.generation_timeout`, `planning.generation_rate_limiter_unavailable` | Retry with the same key. |

## Itinerary list with `groupTrips=true`

`GET /api/v1/itineraries?groupTrips=true` returns one row per trip (single-day itineraries as before); `totalCount`
and paging count the grouped rows.

| Row field | Value |
| --- | --- |
| `itineraryId`, `dayNo` | The day being navigated, else today's (trip time zone), else the next one, else the last. |
| `title` | The trip's title when it has one. |
| `status` | Any day `Active`: `Active`; else any `Draft`: `Draft`; else all `Cancelled`: `Cancelled`; else `Completed`. A finished day counts as `Completed`. |
| `validFrom`, `validTo` | First day's start to last day's end. |
| `totalEstimatedCost` | Sum of the days, per person. A single-day row: its own cost. |
| `lateMinutes` | The latest day's minutes after its window; `0` when on time, `null` for an itinerary without a scheduling request. |
| `stopCount` | Sum of the days. |

A member of the trip's group sees one row for the whole trip, with `canManage: false`. The default order is that of
the shown day, not of the merged status.
