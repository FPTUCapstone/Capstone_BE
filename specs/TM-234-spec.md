# TM-234 — Pre-trip Readiness Check for Self-planned Itineraries

Status: **APPROVED 09/12/2026** by Mai Nguyễn Tiến Đạt (D1–D5 + proposed defaults P1–P10 as written; approval
given as "tiếp tục thực hiện task luồng như tôi đã duyệt").
Jira: https://tripmate-capstone.atlassian.net/browse/TM-234
Base: `origin/develop` @ `c47d83d8`

## 1. Why — the gap

SRS FE-03/04, UC-14 and UC-15 cover weather and closure risks **while a trip is under way**. Before the trip
starts, a Traveler's own itinerary (CSP-generated or manual) gets no proactive check:

| Existing piece | What it covers | What it does not cover |
|---|---|---|
| `WeatherForecastCheckpointService` | Booked tour departures (UC-66) | Self-planned itineraries |
| `TripAlertScanner` + `Rerouting/*` (UC-14/15) | Active `TripSession` only (`FsmState` Navigating/Exploring) | Anything before Start |
| `GET /itineraries/{id}/weather-tips` (`WeatherTipRules`) | Day-level tips, computed when the Traveler opens the itinerary | No push, no per-stop flag, no closure check |
| `GET /itineraries/{id}/suggestions?kind=Replace` | Same-category replacements, fit-checked | No indoor alternative for bad weather |
| `AdjustItineraryItems` | Applies a change as a new itinerary version | — |

So a Traveler whose itinerary for tomorrow has an outdoor stop in a thunderstorm, or a stop at a POI that has
been deactivated, learns about it only on the day, after starting navigation.

TM-234 adds a **proactive check the evening before**, one notification, per-stop risk flags, and an indoor
replacement path. It reuses the existing forecast, suggestion and adjust flows and **does not change the CSP
solver or the UC-15 rerouting engine**.

## 2. Agreed decisions (09/12/2026)

| # | Decision |
|---|---|
| D1 | Approach **A**: notify, then let the Traveler fix the plan through existing flows (Suggestions + AdjustItems). No session-less rerouting proposal; UC-15 code is not touched. |
| D2 | The check runs **the evening before**, from **19:00 Asia/Ho_Chi_Minh**. An itinerary accepted after 19:00 for the next day is still checked that evening. |
| D3 | Risks that trigger a notification: (a) thunderstorm / heavy rain at an outdoor stop, (b) POI inactive or closed at the planned arrival, (c) Info-level preparation tips (light rain, heat, UV, cool, wind). |
| D4 | Scope: itineraries with `Status = Active` and `SourceType` `CSPGenerated` or `Manual`. `BookedTour` itineraries are excluded (UC-66 already covers booked tours). |
| D5 | Any change to the itinerary happens only when the Traveler acts (BR-31/33 spirit): the check never edits an itinerary. |

## 3. Proposed defaults — confirm at spec approval

| # | Proposal | Reason |
|---|---|---|
| P1 | D2 is implemented as a job that scans every **15 min** inside the window **19:00–23:59** local of the day before. Each itinerary is checked **once** per local date (see §6). This covers itineraries accepted after 19:00 without touching `AcceptItinerary`. | One mechanism, no coupling to the accept handler. |
| P2 | "Tomorrow" = the local date (UTC+7) of the **first Visit stop's `PlannedArrivalUtc`** of the current version. | Same convention as `weather-tips`. |
| P3 | Only the itinerary **owner** is notified. Travel group members still see the flags when they open the shared itinerary. | Avoid N copies of the same alert. |
| P4 | Storm rule = existing `WeatherTipRules` Warning threshold: `Thunderstorm` or `RainMmPerHour >= 4` in any forecast hour the stop touches (`HourStartsCovering`). Applies to stops whose POI is `IndoorOutdoor = Outdoor`. `Mixed` and `Indoor` are not flagged. | Reuse one threshold, no new weather rule. |
| P5 | Closure rule = POI `Status = Inactive`, **or** opening hours for that weekday exist and do not cover `[PlannedArrival, PlannedDeparture]` (same check as `ItineraryScheduleEvaluator.FitsOpeningHours`). Unknown opening hours → not flagged. | Never guess. |
| P6 | Info tips = the Info rules of `WeatherTipRules` over all visit hours (rain ≥ 40 % or ≥ 0.2 mm/h, apparent ≥ 33 °C, UV ≥ 6, ≤ 20 °C, wind ≥ 10 m/s). Day-level, not per stop. | Same text the itinerary page already shows. |
| P7 | **One** notification per itinerary per date, combining everything found. Warning wording wins when any Warning exists. Info-only → a "prepare" notification. No risk → no notification. | User asked for all three risk kinds; one message keeps it from becoming spam. |
| P8 | Forecast unavailable (integration off, provider error, out of range) → weather part skipped; closure part still runs. If closure risks exist, notify with those; otherwise retry in the next scan of the same window, then record `WeatherUnavailable`. | A provider outage must not hide a closed POI. |
| P9 | Indoor replacement = `GET /suggestions?kind=Replace&replaceItemId=…&indoorOnly=true`: candidates must be `Indoor` **and** `IndoorOutdoorReviewedAtUtc != null`; the same-category constraint is dropped for this mode (an indoor beach does not exist). | Same candidate rule as `SevereWeatherStrategy`. |
| P10 | Feature flag `PreTripCheck:Enabled` default **false**; also requires the Tomorrow integration used by `IDayForecastProvider`. Cap: 100 itineraries per scan, forecast fetched once per 0.1° cell per scan. | Safe rollout, bounded provider calls. |

## 4. Eligibility (all must hold at scan time)

1. Itinerary is the **current version** of its chain (highest `Version` for its `SchedulingRequestId`; a manual
   itinerary without a request is its own chain), `Status = Active`, `SourceType ∈ {CSPGenerated, Manual}`.
2. It has at least one Visit stop with `PlannedArrivalUtc`, `PlannedDepartureUtc` and a POI.
3. Local date of the first Visit arrival (P2) = **tomorrow** relative to the scan's local time.
4. The owner account is active (not locked).
5. No `PreTripCheck` row exists yet for this chain and date (§6), except a pending `WeatherUnavailable` retry (P8).

## 5. Risk rules (codes are stable; text is Vietnamese UI)

| Code | Severity | Per stop? | Rule | Text |
|---|---|---|---|---|
| `pre_trip.storm` | Warning | Yes | P4 | "Dự báo có dông hoặc mưa to trong giờ ghé điểm ngoài trời này" |
| `pre_trip.poi_inactive` | Warning | Yes | P5, `Status = Inactive` | "Điểm này hiện đã ngừng hoạt động" |
| `pre_trip.poi_closed` | Warning | Yes | P5, hours do not cover the visit | "Điểm này có thể đóng cửa vào giờ bạn đến" |
| `weather_tip.*` (existing) | Info | No | P6 | existing `WeatherTipRules` texts |

## 6. Database (one idempotent script + rollback, Database-First)

`database/migrations/20261209_tm234_pre_trip_checks.sql` creates `trip.PreTripChecks`:

| Column | Type | Note |
|---|---|---|
| `id` | bigint identity PK | |
| `traveler_user_id` | bigint FK `Users` | owner |
| `chain_key` | varchar(40) | `SR:{schedulingRequestId}` or `IT:{itineraryId}` |
| `itinerary_id` | bigint FK `Itineraries` | the version that was checked |
| `local_date` | date | P2 |
| `outcome` | varchar(20) | `NoRisk` / `InfoOnly` / `Warning` / `WeatherUnavailable` |
| `warning_count` | int | number of flagged stops |
| `checked_at` | datetime2 (UTC) | `.AsUtcDateTime2()` |
| `notification_id` | bigint null FK `Notifications` | the InApp row, when sent |

Unique index `UQ_PreTripChecks_Chain_Date (chain_key, local_date)` → idempotent across job instances and
retries. Rollback script drops the table. The table also gives TM-238 (metrics) a data source.

Notification de-duplication is guaranteed by this row (inserted in the same transaction as the notifications).

## 7. API (under `/api/v1`, Result + `HandleFailure`)

### 7.1 `GET /itineraries/{itineraryId}/pre-trip-check` — new

Role Traveler; access through `IItineraryAccessService.ResolveCurrentAsync` (owner or active group member).
Computed **on demand** for the current version (fresh forecast, current POI state) — it does not read the stored row.

```json
{
  "itineraryId": 123,
  "date": "2026-12-10",
  "timeZoneId": "Asia/Ho_Chi_Minh",
  "checkedAtUtc": "2026-12-09T12:00:00Z",
  "weatherAvailable": true,
  "stops": [
    { "itineraryItemId": 9, "poiId": 41, "name": "Bãi biển Mỹ Khê",
      "risks": [ { "code": "pre_trip.storm", "severity": "Warning", "text": "…" } ] }
  ],
  "tips": [ { "code": "weather_tip.rain", "severity": "Info", "text": "Mang ô hoặc áo mưa" } ]
}
```

`stops` lists only stops with at least one risk. Itinerary in the past, cancelled or completed → `200` with
`stops: []`, `tips: []`, `weatherAvailable: false`. Errors: existing `ItineraryErrorCodes.NotFound` /
`AccessDenied`.

### 7.2 `GET /itineraries/{itineraryId}/suggestions` — extended

New optional query `indoorOnly` (bool, default `false`), only valid with `kind=Replace` (validator error
otherwise). Behaviour per P9. All other behaviour unchanged.

### 7.3 Apply

No new endpoint. The client swaps the stop with the existing `AdjustItineraryItems` call, which creates a new
version (D5).

## 8. Notifications and push

New `Notification.PreTripCheckType = "PreTripCheck"`, `RelatedEntityType = "Itinerary"`, `RelatedEntityId` =
checked itinerary id. Two rows per send: `Channel = InApp` (inbox, which reads InApp only) and `Channel = Push`.
The Push row is added to the `AlertDeliveryQueue` whitelist and sent by `FirebaseTripAlertPushSender` with data
`{ "type": "PreTripCheck", "itineraryId": "<id>", "date": "<yyyy-MM-dd>" }`.

| Case | Title | Body |
|---|---|---|
| Any Warning | "Lịch trình ngày mai cần xem lại" | "{n} điểm dừng có thể bị ảnh hưởng bởi thời tiết hoặc giờ mở cửa. Mở lịch trình để xem và đổi điểm." |
| Info only | "Chuẩn bị cho lịch trình ngày mai" | up to 3 tip texts joined with " · " |

## 9. Client behaviour (slices C and D)

- **Web** (`ViewSuggestedItineraryPage`) and **Mobile** (itinerary detail): call `pre-trip-check` for
  itineraries dated today or tomorrow; show a banner and a badge on each flagged stop; on a `pre_trip.storm`
  stop show "Tìm điểm trong nhà" (`indoorOnly=true`), on a closure stop "Tìm điểm thay thế" (existing Replace);
  apply via AdjustItems.
- **Manual itineraries** (decided 09/12/2026, option 1): they have no scheduling request, so `AdjustItems` already
  rejects them and `suggestions` now answers `422 itinerary.invalid_state` instead of `500`. Clients show the
  banner and badges for Manual itineraries but **hide** "Tìm điểm trong nhà" and "Tìm điểm thay thế".
- **Mobile push**: tapping `type = PreTripCheck` opens the itinerary detail.

## 10. Acceptance criteria

1. Eligible itinerary for tomorrow with an Outdoor stop and a forecast thunderstorm hour → one `PreTripCheck`
   row `Warning`, one InApp + one Push notification, even when two job instances scan concurrently.
2. Same with an Inactive POI and the forecast provider down → notification with the closure risk (P8).
3. Info-only forecast → "Chuẩn bị…" notification; no-risk → row `NoRisk`, no notification.
4. `BookedTour`, Draft, Cancelled, Completed, non-current versions, itineraries for other dates → not checked.
5. Itinerary accepted at 21:00 for tomorrow → checked in the next scan before 23:59.
6. `GET pre-trip-check`: owner and group member `200`; other Traveler `AccessDenied`; flags match the rules.
7. `suggestions?indoorOnly=true` returns only reviewed Indoor POIs; `indoorOnly` with `kind=Food` → `400`.
8. Flag off → job does nothing; endpoint returns `weatherAvailable: false` with closure risks only.
9. `dotnet build` + `dotnet test` green; CI green. E2E on UAT once per slice.

## 11. Delivery slicing (each slice = one PR to `develop`)

| Slice | Repo | Content |
|---|---|---|
| A | BE | Risk evaluator, `GET pre-trip-check`, `indoorOnly` on suggestions, unit + SQL Server tests |
| B | BE | `trip.PreTripChecks` script + rollback, job (window, interval, cap), notifications, push whitelist |
| C | FE | Banner, stop badges, indoor/replace actions on the itinerary page |
| D | Mobile | Same as C + push tap routing |

## 12. Edge cases (binding; each gets a test in `plans/TM-234-plan.md`)

1. Itinerary adjusted after the notification (new version) → no second notification that day (`chain_key`).
2. Itinerary cancelled after the notification → nothing else sent; endpoint returns empty.
3. Two itineraries on the same date → each checked and notified separately.
4. Stop spanning midnight → date from the first arrival only (P2); hours checked across both days.
5. Forecast does not cover a stop hour → weather part `WeatherUnavailable` for the itinerary, closure still checked.
6. More than 100 eligible itineraries → the rest go to the next scan; nearest first arrival first.
7. Traveler without a push device → Push row fails like other pushes; InApp row still visible.
8. Owner locked between scans → skipped.
9. POI without opening hours → no closure flag; `Mixed` POI → no storm flag.
10. Job started after 23:59 (downtime) → no catch-up for that date; the endpoint still shows flags on demand.

## 13. Out of scope

- Session-less rerouting proposals and any UC-15 change (D1).
- CSP solver changes, including scheduling around booked tours (separate item, CSP owner).
- Booked tours (UC-66) and Email/SMS channels.
- Re-checks after 23:59 or on the day itself (UC-14 covers the active trip).

## 14. Not verified at spec time

- Caching / rate limit of the `IDayForecastProvider` (Tomorrow hourly) implementation.
- Whether Mobile push handling has a generic route for new `type` values.
- Exact replace/apply UI already present in `ItinerarySuggestionsDialog` (Web) and Mobile suggestions.
