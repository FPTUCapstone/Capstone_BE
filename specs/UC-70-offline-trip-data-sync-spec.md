# UC-70 Synchronize Offline Trip Data — Backend spec

Status: **Scope and D1-D10 APPROVED by the developer (2026-11-29, D8 kept); revision 2 below applies the developer's four review points (R1-R4) and awaits approval of the plan.** No code is written before the plan is approved.
Branch: `feature/uc70-offline-trip-sync` (worktree `_wt/Capstone_BE_uc70sync`, based on `origin/develop` 069cd7cc).
Authority: Report 3 SRS section 3.10.3 (BR-165, BR-166, BR-26, BR-37..BR-40, PC-01..PC-06, MSG106, MSG127, MSG128, MSG154..MSG156, MSG32); UC-13 spec ("Event time resolution", "Offline sync" row); schema v7 `trip.OfflineSyncBatches` / `trip.OfflineSyncItems`.
Platform: Traveler on **mobile only**. This spec covers Backend. Mobile/FE are a separate agent's work (see the handoff).

> **Numbering warning.** In this repo `UC-70-spec.md`, `docs/UC-70-*.md`, `20261028_uc70_emergency_cancellation.sql` and `Features/Operator/Tours/Emergency` are the OLD "UC-70" = SRS UC-66 *Handle Weather Warning and Operator Cancellation*. In the current SRS UC-70 is *Synchronize Offline Trip Data* (renumbered from UC-68, SRS change log 03/11/2026). Older UC-13/UC-16 text calls it "UC-72"; that is numbering drift. This task is the SRS UC-70 and never touches the emergency feature. Code lives under `Features/OfflineSync` and uses the error prefix `offline_sync.`.

## 1. Scope

Developer decision (2026-11-29): **option A, approach 1.**

In scope:

1. One batch upload endpoint for a navigation session. Each record is validated, then applied, replayed, kept as a conflict, or rejected, with a per-record result (SRS steps 3-6).
2. Record kinds (this release): **trip-state events** (reach item, skip item, depart, finish) and **GPS points**.
3. Idempotency at record level (BR-166) and batch level.
4. Conflict entries stored server-side and readable/acknowledgeable by the Traveler (BR-165, SRS alt flow "Review the resolved conflicts").
5. Staging every record in the existing v7 inbox tables, with one additive migration.

Non-goals:

- **Activity completion states, visited-POI marks, trip notes, captured photographs.** SRS 3.10.3 lists them, the developer chose option A and deferred them. They need new tables and photo storage and come as a separate task. The envelope (section 4) is extensible; the new kinds are rejected as `unsupported_record_type` until then.
- **Check-in logs.** QR check-in is an Operator scan of the Traveler ticket (UC-43); BR-40 forbids server-confirmed operations offline. A `CheckIn` record is rejected `unsupported_record_type`, never written to `commerce.CheckInLogs`.
- Starting a navigation session, booking, payment (BR-40).
- Creating or modifying an itinerary, its items or its version (BR-26). The navigation session is the only aggregate that changes besides new `TripLocationLogs` rows.
- Mobile local storage, the 150 MB budget release (BR-37), banner/toast UI (client side).
- Alerts, rerouting, group location sharing (UC-14/15/22).
- Background jobs. Processing is synchronous in the request.
- Anti-goal: **no captured Traveler data is lost silently** (PC-05). A rejected record is reported with a reason and a stored `Failed` row; it is never dropped from the response.

## 2. Findings that shape the design

| Fact (verified 2026-11-29) | Consequence |
| --- | --- |
| `TripSession.ReachItem/SkipItem/Depart/Finish` already return `Applied/Replayed/NotInSnapshot/AlreadyReached/SessionCompleted/SessionInterrupted`, and reach/skip/depart are idempotent. | Trip-state records reuse these methods; no second state machine. |
| `TripSession.ResolveEventTime` keeps a device time only when it is not below the session's causal watermark and not beyond `now + ClientClockSkewTolerance`; otherwise it falls back to `now`. | Reused as is. The raw captured time is stored on the inbox row; the *effective* time is on the session. |
| `trip.TripLocationLogs` (`recorded_at`, `synced_at`, `is_offline_captured`) exists and is read by UC-59, but **no code writes it** (UC-15 spec). `TripSession.CurrentLatitude/Longitude` and `LastSyncedAtUtc` exist and are never written. | UC-70 is the first writer of these. |
| `trip.OfflineSyncBatches` (`batch_uuid` UNIQUE, `device_id`, counts, `status`) and `trip.OfflineSyncItems` (`data_type IN ('GpsLog','TripStateChange','CheckIn','Other')`, `client_record_id`, `payload`, `client_timestamp`, `sync_status IN ('Pending','Applied','Failed')`, `error_message`) exist in v7 and on **Azure** (verified read-only: 6 batches, 37 items, all UAT seed rows). No EF entity, no unique index on `client_record_id`. | Reuse; additive migration only; seed rows stay valid (all new columns nullable). |
| `NavigationSessionMutator` loads one session per mutation, re-checks itinerary access under SERIALIZABLE reads, applies lazy expiry and uses the row-version fence with 3 attempts. | The batch handler follows the same transaction/retry shape but loads the session once for the whole batch. |
| Lazy expiry (`ExpireIfDue`) would complete a session whose `ExpiresAtUtc` passed while the phone was offline, and then every offline reach would be `SessionCompleted`. `GET /navigation-sessions/{id}` only evaluates expiry in memory and **does not persist it**; only a mutation persists it. | Decision D5: expiry is evaluated **after** the batch, not before. A session is `Completed` in the DB only after a persisted write (a live action, finish, route finished, group revoke); R1 defines that case. |
| `ReachItem`/`SkipItem`/`Depart` return `SessionCompleted` once `IsTerminal` (except the already-Reached/Skipped replay checks that run first); `Finish` returns `false` on a terminal session. | **No new domain method for state records.** They reuse the existing methods unchanged; on a Completed session a new state record is therefore `Rejected` (R1). |

## 3. Decisions requiring approval

Each is my proposal, not something the SRS states. Please confirm or change.

| # | Decision | Proposal | Why |
| --- | --- | --- | --- |
| D1 | Endpoint shape | `POST /api/v1/navigation-sessions/{sessionId}/offline-sync`, one session per batch. Mobile sends one request per session. | Matches the existing resource and the ownership/access checks. |
| D2 | Batch limit | `OfflineSync:MaxRecordsPerBatch = 500`; more returns `400 offline_sync.batch_too_large`. Mobile chunks. | Bounds one transaction and the payload. Configurable. |
| D3 | Ordering | Records are applied by `capturedAtUtc` ascending, ties by array index. | SRS step 4. |
| D4 | Conflict rule for trip-state records (the only "field" with a server-side change) | The conflicting field is the item status. See table 3.1. Server wins, the local intent is kept as a conflict entry. | BR-165 mapped to this domain. |
| D5 | Expiry | Records captured at or before `ExpiresAtUtc` are valid even if the session is **still Open in the DB** past expiry. Expiry is applied after the batch (`ExpireIfDue(now)`). Records captured after `ExpiresAtUtc` are rejected `captured_after_session_end`. An effective event time never exceeds `ExpiresAtUtc` (R3). | Otherwise a long offline trip loses all its data. |
| D6 | GPS side effect | An accepted point is a `TripLocationLogs` row (`recorded_at = capturedAtUtc`, `synced_at = now`, `is_offline_captured = 1`). `TripSession.CurrentLatitude/Longitude` is set from the newest accepted point only if that point is newer than the newest existing log of the session. `LastSyncedAtUtc = now` only when the batch has at least one `Applied` record (a batch of only `Replayed`/`Conflict`/`Rejected` results leaves it unchanged). | UC-59 reads these. |
| D7 | Finish offline | `Finish` is accepted, and its time goes through `ResolveEventTime` (not forced to server time). | UC-13 queues completion offline; the SRS wants real capture time. |
| D8 | Conflict review | `GET .../offline-sync/conflicts` (unacknowledged by default) and `PUT .../offline-sync/conflicts/{itemId}/acknowledgement`. Acknowledgement only stamps a column. | SRS alt flow steps 12-14. May be dropped if you prefer response-only conflicts. |
| D9 | `localVersion` | Optional integer >= 1 per record, stored and echoed, **not** used for conflict detection. Conflicts use the server item state and its timestamp. | The SRS's "server version" has no counterpart on a navigation item. |
| D10 | Incomplete record | Missing/invalid required field, **including `localVersion` < 1**, → rejected `incomplete_record` (BR-38); one bad record never turns the whole batch into a `400`. The request itself stays `200`. | SRS abnormal 3.a1. |
| R1 | Session already `Completed` in the DB | Only `GpsPoint` is backfilled (when `capturedAtUtc <= EndedAtUtc`). State records are `Rejected` `session_completed`, except the idempotent cases which are `Replayed` (table 3.1). **No new domain method**; `FsmState`, `ExploringItemId` and item rows are never changed on a terminal session. | Developer review 2026-11-29. Backfilling items would need a domain method that rewrites history on a closed session; not worth it. |
| R2 | Retry of a `Rejected` record | The inbox row is kept and a later submission of the same `clientRecordId` (same or another `batchId`) returns `Rejected` with the **original** `reasonCode`, never re-evaluated. Batch counters are recomputed from the batch's own rows, never incremented. | PC-05: Mobile must not delete a rejected local record by mistake. |
| R3 | Event time at/after expiry and before start | `effectiveAt = min(ResolveEventTime(...), ExpiresAtUtc)`; a record with `capturedAtUtc < StartedAtUtc - ClientClockSkewTolerance` is `Rejected` `captured_before_session_start`. | Prevents `ReachedAtUtc`/`SkippedAtUtc` > `EndedAtUtc` and pre-start history. |
| R4 | Acknowledgement response and payload privacy | `PUT .../acknowledgement` returns `204 NoContent`. `OfflineSyncItems.payload` stores **no coordinates**. | Matches `AcknowledgeAlert`; keeps GPS in one table. |

### 3.1 Trip-state records: outcome table

This table applies to an **Open** session (not Completed, not Interrupted) after the checks of section 3.2. `T` = record `capturedAtUtc`. "Server changed" = the item's `ReachedAtUtc`/`SkippedAtUtc` is later than `T`. A Completed session is handled by the second table in 3.2.

| Record | Server item state | Outcome | Notes |
| --- | --- | --- | --- |
| reach | Pending | **Applied** | |
| reach | Reached | **Replayed** | First timestamp is kept (UC-13). |
| reach | Skipped, skipped at or before `T` | **Applied** | A revisit; the domain allows reach after skip. |
| reach | Skipped, skipped after `T` | **Conflict** | Server skip prevails; local reach kept as entry. |
| skip | Pending | **Applied** | |
| skip | Skipped | **Replayed** | |
| skip | Reached | **Conflict** | Server reach is final (UC-13); local skip kept as entry. |
| depart | session Exploring | **Applied** | |
| depart | session not Exploring | **Replayed** | Same as the live endpoint. |
| finish | session open | **Applied** | |
| reach / skip | item not in the session snapshot | **Rejected** `item_not_in_snapshot` | Activity no longer exists (SRS 3.a1). |

### 3.2 Order of checks for every record (first match wins)

1. `type` not supported → `Rejected` `unsupported_record_type`.
2. Missing/invalid field (`capturedAtUtc` absent or not UTC, `itemId` missing for reach/skip, coordinates missing) → `incomplete_record`; GPS out of range → `invalid_coordinates`.
3. `capturedAtUtc > now + ClientClockSkewTolerance` → `captured_in_future`.
4. `capturedAtUtc < StartedAtUtc - ClientClockSkewTolerance` → `captured_before_session_start` (R3, **all** kinds).
5. Session `Interrupted` → `session_interrupted` (**all** kinds including `GpsPoint`; an emergency-stopped departure is not backfilled).
6. `capturedAtUtc > (EndedAtUtc ?? ExpiresAtUtc)` → `captured_after_session_end` (**all** kinds including `GpsPoint`).
7. `GpsPoint` → `Applied` (a Completed session accepts it when check 6 passed, R1).
8. State record → the domain method decides (table 3.1). On an **Open** session the table above applies. On a **Completed** session (R1; `FsmState`, `ExploringItemId` and items never change):

| Record | Item / session state | Outcome |
| --- | --- | --- |
| reach / skip | item not in the session snapshot | **Rejected** `item_not_in_snapshot` (evaluated before `session_completed`, as `ReachItem`/`SkipItem` already do) |
| reach | item already Reached | **Replayed** |
| reach | any other item state | **Rejected** `session_completed` |
| skip | item already Skipped | **Replayed** |
| skip | item Reached | **Conflict** (server reach is final; entry kept) |
| skip | item Pending | **Rejected** `session_completed` |
| depart | any | **Rejected** `session_completed` |
| finish | any (`Finish` returns `false`) | **Replayed** |

These are exactly the results the existing domain methods already return (`Replayed`, `AlreadyReached`, `SessionCompleted`); the handler only maps them, it adds no domain method for state records.

### 3.3 Event time (R3)

For `ItemReached`, `ItemSkipped`, `Departed`, `Finished` on an Open session the effective time is `min(session.ResolveEventTime(capturedAtUtc, now, tolerance), session.ExpiresAtUtc)`. `ResolveEventTime` falls back to `now` when the captured time is below the causal watermark, so on a session already past `ExpiresAtUtc` the cap keeps `ReachedAtUtc`, `SkippedAtUtc`, the history rows and a later `EndedAtUtc` from exceeding `ExpiresAtUtc`. Implemented as one new domain method `TripSession.ResolveOfflineEventTime(...)` that calls `ResolveEventTime` and applies the cap (the live endpoints keep calling `ResolveEventTime`). `TripLocationLogs.recorded_at` is `capturedAtUtc` as sent (already bounded by checks 3, 4, 6).

## 4. API contract

Auth: `Traveler`. 401 unauthenticated. The caller must own the session and still pass the current itinerary access check (same as the live navigation endpoints). A caller cannot supply an owner id.

### 4.1 `POST /api/v1/navigation-sessions/{sessionId}/offline-sync`

```json
{
  "batchId": "6f1c2a38-0d5e-4a39-9b44-1b2f6a9e0c11",
  "deviceId": "android-3f9c",
  "records": [
    { "clientRecordId": "r-0001", "type": "GpsPoint",   "capturedAtUtc": "2026-11-29T02:15:00Z",
      "localVersion": 1, "latitude": 16.0544, "longitude": 108.2022 },
    { "clientRecordId": "r-0002", "type": "ItemReached", "capturedAtUtc": "2026-11-29T02:20:00Z",
      "localVersion": 1, "itemId": 8812 },
    { "clientRecordId": "r-0003", "type": "ItemSkipped", "capturedAtUtc": "2026-11-29T03:05:00Z", "itemId": 8813 },
    { "clientRecordId": "r-0004", "type": "Departed",    "capturedAtUtc": "2026-11-29T03:10:00Z" },
    { "clientRecordId": "r-0005", "type": "Finished",    "capturedAtUtc": "2026-11-29T08:00:00Z" }
  ]
}
```

- `batchId`: UUID, required, the client's retry key. `deviceId`: 1-150 chars. `records`: 1..`MaxRecordsPerBatch`.
- `clientRecordId`: 1-100 chars, unique per Traveler **across all batches** (the idempotency key, BR-166). A record whose `clientRecordId` is missing, empty or longer than 100 cannot be keyed: it is reported in `results` with its array `index` as `Rejected` `incomplete_record` and **not stored** (so a retry cannot create duplicate rows; its batch counters are not touched, only the response `summary`).
- **Stored-outcome echo (R2).** A `clientRecordId` that already has an inbox row (same or another `batchId`, also a duplicate inside the same request) is never re-evaluated. The stored outcome is returned: stored `Applied` → `Replayed`; stored `Replayed` → `Replayed`; stored `Conflict` → `Conflict` with the original `conflict` block; stored `Rejected` → `Rejected` with the **original** `reasonCode`. If the stored row belongs to another session of the same Traveler the record is `Rejected` `client_record_id_reused` (not stored).
- `type` (constants on the request record, zero magic strings): `GpsPoint`, `ItemReached`, `ItemSkipped`, `Departed`, `Finished`. Any other string (including `CheckIn`, `Note`, `Photo`, `ActivityCompleted`) → record rejected `unsupported_record_type`.
- GPS: latitude -90..90, longitude -180..180, 6 decimal places kept.
- `capturedAtUtc`: required and UTC (`Z` / zero offset), otherwise the record is `incomplete_record`; later than `now + ClientClockSkewTolerance` → record rejected `captured_in_future`.

Response `200`:

```json
{
  "batchId": "6f1c2a38-...",
  "status": "Completed",
  "syncedAtUtc": "2026-11-29T09:00:03Z",
  "summary": { "total": 5, "applied": 3, "replayed": 0, "conflicts": 1, "rejected": 1 },
  "results": [
    { "index": 0, "clientRecordId": "r-0001", "type": "GpsPoint", "outcome": "Applied" },
    { "index": 2, "clientRecordId": "r-0003", "type": "ItemSkipped", "outcome": "Conflict",
      "conflict": { "conflictId": 991, "field": "ItemStatus", "localValue": "Skipped",
                    "serverValue": "Reached", "appliedValue": "Reached" } },
    { "index": 5, "clientRecordId": "r-0006", "type": "Note", "outcome": "Rejected", "reasonCode": "unsupported_record_type" }
  ],
  "session": { "...": "NavigationSessionResponse after the batch" }
}
```

- `results` has one entry per request record, in request order; `index` is the array position (the only handle for a record without a usable `clientRecordId`).
- `outcome` ∈ `Applied | Replayed | Conflict | Rejected` (constants). Mobile may release the local copy for the first three (PC-05: rejected ones stay on the device and are shown). The stored-outcome echo of R2 (section 4.1 above) makes every retry return the original `Conflict` block or the original `Rejected` `reasonCode`, so a lost response is recoverable and a rejected record is never reported as success.
- `reasonCode` values (constants on the response/handler, shown here without the `offline_sync.` prefix): `unsupported_record_type`, `incomplete_record`, `invalid_coordinates`, `captured_in_future`, `captured_before_session_start`, `captured_after_session_end`, `session_interrupted`, `session_completed`, `item_not_in_snapshot`, `client_record_id_reused`.
- Batch counters (`total_items`, `success_items`, `failed_items`) are **recomputed from the batch's own stored rows** after every request (success = Applied + Replayed + Conflict, failed = Rejected), never incremented. Re-sending a batch, or a record already stored by an earlier batch, therefore never double-counts. Unkeyed records (no usable `clientRecordId`) appear only in the response `summary`.
- `session` lets Mobile refresh its state without a second call.

Request-level failures (whole request, nothing stored):

| Status | Code | When |
| --- | --- | --- |
| 400 | validation ProblemDetails | empty/invalid `batchId`, `deviceId`, empty `records`. |
| 400 | `offline_sync.batch_too_large` | more than the limit (D2). |
| 401 | | no auth. |
| 403 | `navigation.access_denied` | not the owner, or itinerary access lost (SRS MSG32 case at request level). |
| 404 | `navigation.session_not_found` | |
| 409 | `offline_sync.batch_id_conflict` | `batchId` already used by another Traveler or for another session. |
| 500 | | unexpected; record rows rolled back, Mobile retries the same batch (idempotent). |

Retrying the same `batchId` for the same Traveler and session is the normal resume path: already processed `clientRecordId`s return their stored outcome, the rest are processed.

### 4.2 `GET /api/v1/navigation-sessions/{sessionId}/offline-sync/conflicts` (D8)

Query `includeAcknowledged` (default false). Returns the Traveler's conflict entries for the session: `conflictId`, `clientRecordId`, `type`, `itemId`, `field`, `localValue`, `serverValue`, `appliedValue`, `capturedAtUtc`, `resolvedAtUtc`, `acknowledgedAtUtc`. Ordered by `capturedAtUtc`.

### 4.3 `PUT /api/v1/navigation-sessions/{sessionId}/offline-sync/conflicts/{conflictId}/acknowledgement` (D8)

Returns **`204 NoContent`** with no body, like `AcknowledgeAlert` (`PUT .../alerts/{incidentId}/acknowledgement`). Idempotent: a second call also returns `204` and keeps the first acknowledgement time. `401` unauthenticated, `403 navigation.access_denied` when the session is not the caller's, `404 offline_sync.conflict_not_found` when the entry is not the caller's or not in that session. Declared `ProducesResponseType` 204/403/404.

## 5. Data (migration `database/migrations/20261129_uc70_offline_trip_data_sync.sql`)

Additive and idempotent (`IF COL_LENGTH ... IS NULL`). No data is rewritten; the 37 UAT seed rows keep working because every new column is nullable.

`trip.OfflineSyncBatches`: one new column `session_id BIGINT NULL` (FK `trip.TripSessions`, `ON DELETE CASCADE`) plus index `IX_OfflineSyncBatches_Session (session_id)`. The existing `success_items`/`failed_items` carry the counts (applied + replayed + conflict → success, rejected → failed); `status` ends `Completed`.

`trip.OfflineSyncItems`:

| Column | Type | Purpose |
| --- | --- | --- |
| `traveler_user_id` | `BIGINT NULL` FK `dbo.Users` | Scope of the idempotency key. |
| `record_type` | `VARCHAR(30) NULL` | The client `type` (the v7 `data_type` CHECK only allows 4 values, so `GpsPoint` → `GpsLog`; `ItemReached/ItemSkipped/Departed/Finished` → `TripStateChange`; rejected unsupported kinds → `Other`). |
| `outcome` | `VARCHAR(10) NULL` CHECK `IN ('Applied','Replayed','Conflict','Rejected')` | Per-record result. `sync_status`: Applied/Replayed/Conflict → `Applied`, Rejected → `Failed`, with `error_message` = reason code. |
| `local_version` | `INT NULL` | BR-39, echoed. |
| `conflict_field` / `local_value` / `server_value` / `applied_value` | `VARCHAR(30)` / `NVARCHAR(200)` ×3, NULL | Conflict entry (BR-165). |
| `resolved_at` | `DATETIME2 NULL` | When the conflict was resolved. |
| `acknowledged_at` | `DATETIME2 NULL` | D8. |

Unique filtered index `UX_OfflineSyncItems_Traveler_ClientRecord (traveler_user_id, client_record_id) WHERE traveler_user_id IS NOT NULL AND client_record_id IS NOT NULL`. Index `IX_OfflineSyncItems_Conflicts (traveler_user_id, outcome, acknowledged_at)` filtered to `outcome = 'Conflict'`.

`payload` holds a compact JSON built by the server with only the non-location fields: `{ "type": ..., "itemId": ..., "localVersion": ..., "effectiveAtUtc": ... }`. **It never contains latitude or longitude** (R4); a GPS record's coordinates exist only in `trip.TripLocationLogs` (and are not stored at all for a rejected GPS record). `client_timestamp` = `capturedAtUtc`. For a `Rejected` row `error_message` holds only the `reasonCode`, which is what the stored-outcome echo (R2) returns.

`trip.TripLocationLogs`: no schema change.

Rollback script `database/migrations/rollback/20261129_uc70_offline_trip_data_sync.sql` drops the new indexes and columns; it is documented as destructive for conflict entries.

**Azure:** per the "migrate before merge" rule, the migration must be applied on Azure SQL (dry run, then real) before the PR is merged, because `develop` auto-deploys. Verification SQL checks columns, indexes and the ledger entry.

## 6. Domain and application design

- Domain: `TripSession.RecordPosition(latitude, longitude)` (range-checked; sets `CurrentLatitude/Longitude`; the **handler** decides whether the point is newer than the newest existing `TripLocationLogs.recorded_at` of the session and than the other points of the batch, because the session does not know its log history, D6), `TripLocationLog.Create(...)` (the entity is a read model today), `TripSession.MarkSynced(nowUtc)` and `TripSession.ResolveOfflineEventTime(...)` (R3). No new method changes `FsmState`, `ExploringItemId` or item rows; state records use the existing `ReachItem/SkipItem/Depart/Finish` unchanged (R1). `OfflineSyncBatch` and `OfflineSyncItem` entities (EF mappings with `AsUtcDateTime2()`), constants for `type`, `outcome`, `reasonCode`, `conflict field` on the entities/request record. No EF migrations (database-first).
- Application: `Features/OfflineSync/Submit` (`SubmitOfflineSyncCommand`, validator, handler), `Features/OfflineSync/Conflicts` (list query, acknowledge command), `OfflineSyncErrorCodes`, `OfflineSyncOptions` (`MaxRecordsPerBatch`, validated like `NavigationSessionOptions`).
- Handler flow, one SERIALIZABLE-access transaction with the same 3-attempt retry on `DbUpdateConcurrencyException`/deadlock as the mutator: load session (items, state history, itinerary) → ownership + itinerary access → find or create the batch (409 on mismatch) → load existing items for these `clientRecordId`s and echo their stored outcomes (R2) → sort the remaining records (D3) → per record: run the checks of section 3.2, then apply through `TripSession` or `RecordPosition`, and create the item row with its outcome (a `Rejected` keyed record is stored too) → `ExpireIfDue(now)` after the loop (D5) → recompute the batch counters from its rows and set `status`/`synced_at` → one `SaveChangesAsync` behind the row-version fence → project the response. A unique-index violation on a concurrent duplicate re-runs the attempt, which then replays.
- Controller `NavigationSessionsController` gains three actions, no business logic, `HandleFailure` for failures. Request records go in `NavigationSessionRequests.cs`.
- The derived behaviour signal of reach/skip (UC-10 item 6) is recorded for `Applied` reach/skip records only, with the effective time, exactly as the live endpoints do.
- Logs and metrics: counters per outcome (reuse the `NavigationSessionMetrics` style). **Logs never contain coordinates, tokens or `clientRecordId` lists**, only counts and ids.
- Audit: no new audit event; the inbox rows are the trail.

## 7. Security and privacy

- Owner-only; the owner comes from the token, never the body.
- GPS is personal data: coordinates are stored **only** in `trip.TripLocationLogs` (existing, UC-59 reads it for Staff/Admin). They are not in `OfflineSyncItems.payload`, `error_message`, conflict values, logs or metrics (R4).
- `payload` is JSON built by the server from validated non-location fields, never the raw request body, so unexpected content is not persisted.
- Consequence: the inbox alone cannot replay a GPS trail; `TripLocationLogs` is the source for that. This is accepted because the inbox exists for idempotency and audit of outcomes, not as a second copy of the location data.
- Rate limiting follows the existing API policy; the batch limit bounds one request.

## 8. Tests (written first, per the plan)

- Domain unit: `RecordPosition` (newer/older point, range), `MarkSynced`, `ResolveOfflineEventTime` (cap at `ExpiresAtUtc`, fallback to now, watermark), every row of tables 3.1 and 3.2 through the batch handler.
- R1: on a session already `Completed` in the DB: GPS with `T <= EndedAtUtc` applied, with `T > EndedAtUtc` rejected; reach/skip/depart rejected `session_completed`; reach on a Reached item, skip on a Skipped item and finish return `Replayed`; skip on a Reached item is a `Conflict`; `FsmState`, `ExploringItemId`, item times and history are unchanged.
- R2: resubmitting a `Rejected` record with the same and with another `batchId` returns `Rejected` with the original `reasonCode`; the batch counters stay identical after N retries; an unkeyed record is not stored and cannot inflate the counters.
- R3: an offline reach on a session past `ExpiresAtUtc` stores `ReachedAtUtc <= ExpiresAtUtc` and the resulting `EndedAtUtc <= ExpiresAtUtc`; `capturedAtUtc < StartedAtUtc - tolerance` is rejected for GPS and for state records; `session_interrupted` and `captured_after_session_end` apply to `GpsPoint`.
- R4: the acknowledgement endpoint returns `204` with an empty body on the first and the second call; no stored `payload` contains `latitude` or `longitude`.
- Handler tests (SQL Server integration, same fixtures as `Navigation` tests): batch of mixed records; ordering by capture time; idempotent resubmission of the same batch and of single records across batches; conflict entry content; rejected kinds (`CheckIn`, `Note`, `Photo`); incomplete records; session Interrupted; expiry after the batch (D5); concurrent duplicate submission; ownership/access denial; limit exceeded; GPS rows `is_offline_captured = 1`, `synced_at` set, `CurrentLatitude` update rule.
- API tests: status codes in section 4, ProblemDetails shape, ack idempotency, list filters.
- Migration test with the repo's pre-migration fixture schema: applies to a DB holding the seed-style rows without violating the new unique index.
- Regression: existing Navigation, UC-59 and Emergency tests unchanged and green.

## 9. Open items for the handoff (not blocking this spec)

- Mobile needs a local queue that assigns a stable `clientRecordId` and `capturedAtUtc` to every action and GPS point, retries the same `batchId`, and frees only `Applied/Replayed/Conflict` records.
- The Mobile UC-13 live endpoints keep working while online; the queue should switch to this endpoint only for records captured offline.
- FE (web) has no scope in this UC.
- Photos, notes, activity completion and visited-POI sync are a follow-up spec; the `type` field is the extension point.
