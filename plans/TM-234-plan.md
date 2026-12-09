# TM-234 — Implementation plan (BE slices A and B)

Spec: `specs/TM-234-spec.md` (APPROVED 09/12/2026). Branch `feature/tm234-pre-trip-readiness-check` from
`origin/develop` @ `c47d83d8`. Worktree `D:/CapStone/.worktrees/tm234-pretrip-be`.
Verification per task: `dotnet build TripMate.slnx -c Release` + the listed test filter; full
`dotnet test TripMate.slnx -c Release --filter "Category!=SqlServer&Category!=Redis"` at the end of each slice.

Each task: failing test first → minimal code → refactor → review against spec (Critical blocks).

## Slice A — evaluator, endpoint, indoor suggestions (PR 1)

| # | Task | Files | Tests (Red first) |
|---|---|---|---|
| A1 | `PreTripRiskRules` (pure): `StormAt(hours)` = Warning threshold of `WeatherTipRules`; `ClosureOf(poi, arrival, departure, tz)` → `Inactive` / `Closed` / `null` (P5: unknown hours → null, `IsClosed` → closed, overnight hours handled); risk codes + Vietnamese texts as constants. | `Application/Features/Itineraries/PreTripCheck/PreTripRiskRules.cs` | `PreTripRiskRulesTests`: storm by thunderstorm / by 4 mm/h / not by 3.9 mm/h; closed day; before open; after close; departure past close; overnight hours; unknown hours; inactive wins. |
| A2 | `PreTripCheckEvaluator`: given an itinerary id, loads Visit stops (+POI, hours), fetches hourly forecast once per 0.1° cell via `IDayForecastProvider` (timeout from options), applies A1 + `WeatherTipRules.Evaluate` for Info tips, returns `PreTripCheckResult(Date, WeatherAvailable, Stops, Tips, Outcome)`. Storm only for `Outdoor` POIs (P4). Forecast failure/missing hour → `WeatherAvailable=false`, closure still evaluated (P8). | `…/PreTripCheck/PreTripCheckEvaluator.cs`, `PreTripCheckResult.cs`, `PreTripCheckOptions.cs` (+validator), DI | `PreTripCheckEvaluatorTests` (in-memory DB + fake provider): outdoor storm flagged; indoor/mixed not flagged; inactive POI flagged with provider down; info-only outcome; no-risk outcome; one call per cell; hour not covered → weather unavailable; rest items ignored; midnight crossing date. |
| A3 | `GetItineraryPreTripCheckQuery` + handler + validator: access through `IItineraryAccessService` (owner or group member); non-Active / past → empty result; maps result to DTO of spec §7.1. | `…/PreTripCheck/GetItineraryPreTripCheckQuery*.cs` | handler tests: owner ok, access failure passes through, cancelled itinerary empty, past itinerary empty, DTO shape. |
| A4 | Endpoint `GET /api/v1/itineraries/{id}/pre-trip-check` (Traveler). | `Api/Controllers/V1/ItinerariesController.cs` | API test: 401 without token; 200 for owner (existing integration test style). |
| A5 | `indoorOnly` on suggestions: query param + validator (only with `Replace`) + `LoadPlacesAsync` filter `Indoor` & reviewed, skipping same-category/food branches; controller `[FromQuery] bool indoorOnly = false`. | `Suggestions/GetItinerarySuggestionsQuery*.cs`, handler, controller | validator: `indoorOnly` + `Food` → error; handler: only reviewed indoor returned, outdoor/unreviewed excluded, default unchanged. |

## Slice B — check record, job, notifications, push (PR 2)

| # | Task | Files | Tests |
|---|---|---|---|
| B1 | DB: `database/migrations/20261209_tm234_pre_trip_checks.sql` (idempotent) + `…_rollback.sql`; entity `PreTripCheck` (factory, outcome constants), EF configuration (`trip.PreTripChecks`, `.AsUtcDateTime2()`, unique `UQ_PreTripChecks_Chain_Date`), `DbSet` on `IApplicationDbContext`. | Domain entity, Infrastructure configuration, `ApplicationDbContext`, test `TestDbContext` | entity factory tests; SQL Server test (Category=SqlServer) for the unique index. |
| B2 | `Notification.PreTripCheckType`, `ItineraryRelatedEntityType`, titles/bodies (§8) + builder producing the InApp + Push pair. | `Domain/Entities/Notification.cs`, `…/PreTripCheck/PreTripCheckNotifications.cs` | Warning text with count; info-only joins ≤ 3 tips; no-risk → none. |
| B3 | `PreTripCheckScanner.ScanAsync(now)`: window 19:00–23:59 local (P1); eligibility §4 (current version, Active, CSP/Manual, tomorrow, owner active, no row yet or retryable `WeatherUnavailable`); cap 100, nearest first; per itinerary → evaluate → insert row + notifications in one `SaveChanges`; unique-violation → skip (another instance won); P8 retry rule (last scan of the window records `WeatherUnavailable`). | `…/PreTripCheck/PreTripCheckScanner.cs` | outside window no-op; flag off no-op; each excluded case of §4; warning → row + 2 notifications; second scan no duplicate; adjusted version (same chain) no second notification; two itineraries same day both checked; weather down + no closure → no row until last scan; locked owner skipped; cap respected. |
| B4 | `PreTripCheckBackgroundService` (Infrastructure): loop every `ScanInterval` (15 min), scope per run, error logging like `TripAlertScanBackgroundService`; register only when enabled. | `Infrastructure/…/PreTripCheckBackgroundService.cs`, DI, `appsettings.json` section `PreTripCheck` (Enabled=false) | options validator tests; DI registration test if pattern exists. |
| B5 | Push: add `PreTripCheckType` to `AlertDeliveryQueue` claim whitelist; `FirebaseTripAlertPushSender` data `{type: "PreTripCheck", itineraryId, date}`. | `Infrastructure/TripAlerts/AlertDeliveryQueue.cs`, `FirebaseTripAlertPushSender.cs` | sender data mapping test; queue SQL test (Category=SqlServer) if the queue has one. |

### Slice B implementation notes (09/12/2026)

- The entity is `ItineraryPreTripCheck` (table `trip.PreTripChecks`): a type named `PreTripCheck` would clash with
  the `Features.Itineraries.PreTripCheck` namespace. Outcome constants live on the entity; `PreTripCheckResult` reuses them.
- P8 needs no row update: a `WeatherUnavailable` result without closures is not saved until the last scan of the
  window (`now + ScanInterval >= local midnight`), so eligibility stays "no row for this chain and date".
- `PreTripCheckBackgroundService` is always registered and returns at start when `PreTripCheck:Enabled=false`; the
  scanner also no-ops when off, so acceptance 8 holds for both. `ScanInterval` is validated at startup (1 min to 1 h).
- B5 changes only `AlertDeliveryQueue` (claim, stop and data branches). `FirebaseTripAlertPushSender` already sends
  the claim's data unchanged, so it needs no change.
- Concurrency (acceptance 1) and the push claim are covered by `PreTripCheckScannerSqlServerTests` on SQL Server.

## Out of this plan

Slices C (FE) and D (Mobile) get their own plans in their repos after slice A's contract is merged.

## Definition of Done (per slice)

Build green, all non-SQL tests green, new SQL Server tests green locally when a SQL Server is available
(otherwise `NOT_VERIFIED` locally, CI decides), self-review of the diff against spec §10/§12, no commit/push
without the developer's explicit instruction.
