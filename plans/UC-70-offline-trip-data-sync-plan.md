# UC-70 Synchronize Offline Trip Data — Backend Implementation Plan

Status: **DRAFT — awaiting developer approval (2026-11-29).** Spec `specs/UC-70-offline-trip-data-sync-spec.md` is approved (scope, D1-D10; R1-R4 applied by the developer's review of 2026-11-29).
Branch: `feature/uc70-offline-trip-sync`, worktree `_wt/Capstone_BE_uc70sync`, based on `origin/develop` 069cd7cc.
Tasks are sequential and independently testable. Each task is TDD (failing test first, never write the code before its test), ends green, and gets a review pass against the spec before the next starts. A Critical finding blocks the next task.

> This is the SRS UC-70 *Synchronize Offline Trip Data*. The old "UC-70" files in this repo (emergency cancellation) are out of scope and must stay untouched: `specs/UC-70-spec.md`, `plans/UC-70-plan.md`, `docs/UC-70-*.md`, `Features/Operator/Tours/Emergency`, migration `20261028_uc70_emergency_cancellation.sql`.

## Ground rules for every task

- No EF migrations (database-first). The only SQL change is the one migration in T4.
- `*.cs` files have **no final newline** (`.editorconfig`); strip the newline the Write tool adds.
- Scheduling golden tests rewrite five tracked JSON files on every `Application.UnitTests` run: `git restore tests/**/Scheduling/Golden` afterwards, and never stage them.
- Do not touch `Features/Scheduling/Common|Csp|Routing`, the old-UC-70 Emergency feature, or UC-59/UC-13 behaviour. Live navigation endpoints keep calling `ResolveEventTime`.
- Business rules not in the approved spec are not invented: stop, ask, document (AGENTS 1.1).
- Zero magic strings (AGENTS 4.1): record types, outcomes, reason codes, conflict field and error codes are `public const string` on their owning type, used by validators, handlers and tests.
- `Result` / `HandleFailure`, no business exceptions. Logs and metrics never contain coordinates, tokens, or `clientRecordId` lists (spec 6/7).
- No commit, push or PR unless the developer asks. Proposal (P3): one local commit per finished task (`feat(trip): ...`) once this plan is approved, no push.
- The main `Capstone_BE` checkout holds uncommitted TM-300 work: never touch it. All work stays in this worktree.

## Commands

| Name | Command (from the worktree root) |
| --- | --- |
| Build | `dotnet build TripMate.slnx -c Release` |
| Application unit | `dotnet test tests/TripMate.Application.UnitTests -c Release` |
| Infrastructure unit | `dotnet test tests/TripMate.Infrastructure.UnitTests -c Release` |
| API non-SQL integration | `dotnet test tests/TripMate.Api.IntegrationTests -c Release --filter "Category!=SqlServer&Category!=Redis"` |
| SQL Server integration | set `TRIPMATE_SQLSERVER_TEST_CONNECTION` to the local test instance (never printed or committed), then `dotnet test tests/TripMate.Api.IntegrationTests -c Release --filter "Category=SqlServer"`. Without the variable these tests **skip silently**; every task that lists them must show them as *passed*, not skipped. |

**T0 — Baseline gate (before T1, after plan approval).** On the clean worktree run Build and the suites above and record the pass counts. Do not start on a red baseline. Known noise: the 4 flaky Scheduling Golden failures seen once on another branch; re-run before calling it red, and say so in the report. Restore the golden files afterwards.

SQL Server tests matter: the unit `TestDbContext` does not enforce foreign keys, unique indexes, or the `datetime2` mapping, so the idempotency and migration behaviour can only be proven on real SQL Server (T4, T10).

---

## T1 — Options, constants, error codes, contracts

Goal: configuration and shared contract types. No behaviour.

Files (new), `src/TripMate.Application/Features/OfflineSync/Common/`:
- `OfflineSyncOptions.cs`: section `OfflineSync`, `MaxRecordsPerBatch` (default 500, valid 1-2000, plan addition P2) + `OfflineSyncOptionsValidator` (same style as `NavigationSessionOptionsValidator`).
- `OfflineSyncErrorCodes.cs`: `offline_sync.batch_too_large`, `offline_sync.batch_id_conflict`, `offline_sync.conflict_not_found` (request-level; session errors keep `NavigationErrorCodes`).
- `OfflineSyncRecordTypes.cs` (`GpsPoint`, `ItemReached`, `ItemSkipped`, `Departed`, `Finished` + `Supported` set), `OfflineSyncOutcomes.cs` (`Applied`, `Replayed`, `Conflict`, `Rejected`), `OfflineSyncReasonCodes.cs` (the 10 codes of spec 4.1), `OfflineSyncConflictFields.cs` (`ItemStatus`).
- `OfflineSyncResponses.cs`: `OfflineSyncResponse`, `OfflineSyncSummary`, `OfflineSyncRecordResult`, `OfflineSyncConflictResponse`, `OfflineSyncConflictEntry`.

Edits: `src/TripMate.Infrastructure/DependencyInjection.cs` (bind and validate `OfflineSyncOptions`, next to `NavigationSessionOptions`), `src/TripMate.Api/appsettings.json` (`OfflineSync` section with the default).

Tests first (`tests/TripMate.Application.UnitTests/Features/OfflineSync/`): `OfflineSyncOptionsValidatorTests` (defaults, 0 and 2001 rejected), `OfflineSyncContractTests` (every `Supported` type is a const, reason codes unique, response JSON shape camelCase with `index`).

Verify: Application unit (filter `OfflineSync`), Build.
DoD: options validated at start-up; contract types round-trip; nothing else changed; baseline counts unchanged.

## T2 — Domain: session position, sync stamp, offline event time

Goal: pure domain, no EF/HTTP.

Files (edit): `src/TripMate.Domain/Entities/TripSession.cs`, `src/TripMate.Domain/Entities/TripLocationLog.cs`.
- `TripSession.RecordPosition(decimal latitude, decimal longitude)`: range-checked, sets `CurrentLatitude/Longitude`; does not touch `FsmState`, `ExploringItemId`, items or history.
- `TripSession.MarkSynced(DateTimeOffset nowUtc)`: UTC-checked, sets `LastSyncedAtUtc`.
- `TripSession.ResolveOfflineEventTime(DateTimeOffset? occurredAtUtc, DateTimeOffset nowUtc, TimeSpan tolerance)`: `min(ResolveEventTime(...), ExpiresAtUtc)` (R3). Live callers keep `ResolveEventTime`.
- `TripLocationLog.Create(TripSession session, decimal latitude, decimal longitude, DateTimeOffset recordedAtUtc, DateTimeOffset syncedAtUtc, bool isOfflineCaptured)`: assigns the navigation property (AGENTS 3.2), UTC-only, range-checked, 6-decimal precision kept.

Tests first (`tests/TripMate.Application.UnitTests/Domain/`, next to the existing `TripSession` tests): range rejections; `RecordPosition` leaves state untouched; `MarkSynced` UTC guard; `ResolveOfflineEventTime`: captured time kept, below watermark falls back to `now`, `now` beyond `ExpiresAtUtc` is capped to `ExpiresAtUtc`, a future time beyond tolerance falls back then caps; `TripLocationLog.Create` assigns the navigation property.

Verify: Application unit (domain filter), Build.
DoD: spec R3 timing covered; no infrastructure type referenced from Domain; existing `ResolveEventTime` tests unchanged and green.

## T3 — Inbox entities, EF mapping, DbSets

Goal: the v7 tables become usable. Mapping only; the SQL change is T4.

Files (new): `src/TripMate.Domain/Entities/OfflineSyncBatch.cs`, `OfflineSyncItem.cs`; `src/TripMate.Infrastructure/Persistence/Configurations/OfflineSyncBatchConfiguration.cs`, `OfflineSyncItemConfiguration.cs` (schema `trip`, snake_case columns, `AsUtcDateTime2()`, `ON DELETE CASCADE` to session and batch).
Files (edit): `IApplicationDbContext.cs`, `ApplicationDbContext.cs` (`OfflineSyncBatches`, `OfflineSyncItems`), plus the unit-test `TestDbContext` if it enumerates sets.

Design:
- `OfflineSyncBatch.Create(TripSession session, long travelerUserId, Guid batchId, string deviceId, DateTimeOffset nowUtc)` (scalar `travelerUserId`, no `User` entity and no extra `dbo.Users` query; the `TripSession` navigation is assigned, and every `OfflineSyncItem` created in the same save assigns its `Batch` navigation, AGENTS 3.2); `Recalculate(IEnumerable<OfflineSyncItem>)` sets `total_items`, `success_items`, `failed_items` from the rows (never increments, R2), `status = Completed`, `synced_at`.
- `OfflineSyncItem` factories `Applied`, `Replayed`, `Conflict`, `Rejected` set `data_type` (GpsPoint -> `GpsLog`; the four state kinds -> `TripStateChange`; unsupported -> `Other`), `record_type`, `outcome`, `sync_status` (Rejected -> `Failed`, others `Applied`), `error_message` (reason code only), `payload` built by a server-side builder that has **no coordinate parameter** (R4), `local_version`, `client_timestamp`, conflict columns, `acknowledged_at`; `Acknowledge(nowUtc)` is idempotent (keeps the first time).
- `batch_uuid` is stored as the lowercase `D` string.

Tests first: entity unit tests (every factory, counter recalculation twice gives the same totals, `Acknowledge` twice keeps the first time, payload JSON never contains `latitude`/`longitude`); a mapping test in the Infrastructure unit project if one exists for configurations (follow `TripLocationLogConfiguration` precedent).

Verify: Application + Infrastructure unit, Build.
DoD: entities guard their invariants through factories; no public setters; payload builder cannot take coordinates.

## T4 — Migration, rollback, and SQL Server migration test

Goal: spec section 5, additive and idempotent.

Files (new):
- `database/migrations/20261129_uc70_offline_trip_data_sync.sql`: `BEGIN TRANSACTION`/`COMMIT TRANSACTION`, each column/index guarded (`COL_LENGTH`, `sys.indexes`). The script **must set the options a filtered index needs itself** (`SET QUOTED_IDENTIFIER ON`, `SET ANSI_NULLS ON` ...), because the migration test deliberately runs it under hostile `SET` options (see `NavigationExecutionMigrationSqlServerTests`). Adds: `trip.OfflineSyncBatches.session_id` (FK to `trip.TripSessions`, cascade) + `IX_OfflineSyncBatches_Session`; on `trip.OfflineSyncItems`: `traveler_user_id` (FK `dbo.Users`), `record_type`, `outcome` + `CK_OfflineSyncItems_Outcome`, `local_version`, `conflict_field`, `local_value`, `server_value`, `applied_value`, `resolved_at`, `acknowledged_at`; filtered unique `UX_OfflineSyncItems_Traveler_ClientRecord` and filtered `IX_OfflineSyncItems_Conflicts`. All new columns nullable; **no existing row is rewritten**.
- `database/migrations/rollback/20261129_uc70_offline_trip_data_sync.sql` (drops the new indexes/constraints/columns; header comment says it destroys conflict entries).
- `tests/TripMate.Api.IntegrationTests/Infrastructure/OfflineTripSyncMigrationSqlServerTests.cs`.

Tests first (`[SqlServerFact]`, `Category=SqlServer`): schema v7 + seed-style rows (`client_record_id = 'OB01-004'`, no `traveler_user_id`) then the migration under hostile SET options **runs twice**; seed rows survive untouched; a duplicate `(traveler_user_id, client_record_id)` is rejected while many rows with NULL `traveler_user_id` coexist; `CK_OfflineSyncItems_Outcome` rejects an unknown outcome; rollback restores the original column list. Add a `DatabaseScriptSafetyTests` style text test (guards, `COMMIT TRANSACTION`, the three object names).

Verify: Build; the new SQL tests **passed, not skipped**; the existing `Infrastructure` SQL tests still green.
DoD: migration idempotent; seed rows valid; rollback works. **Not applied to Azure in this task** (see T12).

## T5 — Record validation (checks 1-4)

Goal: pure, table-driven. First half of spec 3.2.

Files (new), `Features/OfflineSync/Submit/`: `OfflineSyncRecordInput.cs` (the parsed request record), `OfflineSyncRecordValidator.cs`: returns accepted input or the rejection reason for: unsupported type; incomplete (`capturedAtUtc` missing/non-UTC, `itemId` missing for reach/skip, coordinates missing, `clientRecordId` unusable); `invalid_coordinates`; `captured_in_future`; `captured_before_session_start` (needs `StartedAtUtc` and the tolerance). `localVersion` < 1 is a **per-record** `incomplete_record` here (developer note 2026-11-29), never a request-level `400`. Also `SubmitOfflineSyncCommandValidator` (FluentValidation): `batchId` not empty, `deviceId` 1-150, `records` not empty. The `MaxRecordsPerBatch` check is **not** in FluentValidation: the handler returns `Result.Failure(offline_sync.batch_too_large)` (mapped to `400` by `HandleFailure`, asserted in T7 and T9) so the documented error code is what the client sees.

Tests first: one row per check and per boundary (tolerance exactly equal, +1 tick); order of checks (a record with an unsupported type and a bad time reports the type); unkeyed record keeps its `index`.

Verify: Application unit (filter `OfflineSync`), Build.
DoD: checks 1-4 of 3.2 covered, no I/O.

## T6 — Record application rules (checks 5-8, tables 3.1/3.2)

Goal: decide the outcome of one accepted record against an in-memory `TripSession`. No EF.

Files (new): `Features/OfflineSync/Submit/OfflineSyncRecordApplier.cs` (+ `OfflineSyncAppliedRecord` result: outcome, reason, conflict entry, effective time).
- Checks 5-6 for **all** kinds incl. `GpsPoint`: `session_interrupted`, `captured_after_session_end` (`EndedAtUtc ?? ExpiresAtUtc`).
- `GpsPoint` -> `Applied`.
- State records call the **existing** `ReachItem/SkipItem/Depart/Finish` with `ResolveOfflineEventTime`; map `Applied/Replayed/NotInSnapshot/AlreadyReached/SessionCompleted` per tables 3.1 and 3.2 (R1): on a Completed session an item that is not in the snapshot is `item_not_in_snapshot` (the domain methods return `NotInSnapshot` before the terminal check; developer note 2026-11-29); conflict detection for reach-after-server-skip (`SkippedAtUtc > T`) and skip-after-server-reach, `session_completed` rejection, idempotent `Replayed`. No domain method changes `FsmState`/items on a Completed session.
- Conflict entry values: `field = ItemStatus`, `localValue` = intended status, `serverValue`/`appliedValue` = the server status.

Tests first (`tests/TripMate.Application.UnitTests/Features/OfflineSync/`): every row of table 3.1 and the second table of 3.2, using a started `TripSession`; Completed and Interrupted sessions; effective time never above `ExpiresAtUtc`; a route-finishing reach inside a batch makes later records follow the Completed rules; reach after skip revisit; depart replay.

Verify: Application unit (filter `OfflineSync`), Build.
DoD: 100% of the spec's outcome rows have a named test; session state of a Completed/Interrupted session unchanged in the tests.

## T7 — Submit command and handler

Goal: the transaction, idempotency, and persistence, spec 6.

Files (new): `SubmitOfflineSyncCommand.cs`, `SubmitOfflineSyncCommandHandler.cs`, `OfflineSyncMetrics.cs` (outcome counters, the `NavigationSessionMetrics` style, tags carry outcome only).
Behaviour (all from spec): same transaction/3-attempt shape as `NavigationSessionMutator` (`ExecuteInTransactionAsync`, serializable itinerary access, retry on `DbUpdateConcurrencyException`/deadlock/unique-index violation) -> load session once with items/history -> ownership and itinerary access (`navigation.access_denied`) -> find or create the batch (`batch_id_conflict` when another Traveler/session owns it) -> load existing items by `clientRecordId` and echo stored outcomes (R2; `client_record_id_reused` for another session) -> sort remaining records (D3) -> validator (T5) then applier (T6) -> create rows (also for `Rejected` keyed records) -> GPS rows via `TripLocationLog.Create` + handler-side newest-point comparison against `MAX(recorded_at)` for `RecordPosition` (D6) -> `MarkSynced(now)` **only when at least one record is `Applied`** -> `ExpireIfDue(now)` after the loop (D5) -> `OfflineSyncBatch.Recalculate` -> `MarkTripSessionProgressForConcurrencyCheck` whenever the session changed (also GPS-only batches) -> one `SaveChangesAsync` -> `DerivedBehaviorSignalRecorder.RecordNavigationAsync` for `Applied` reach/skip only, with the effective time -> response with `NavigationSessionResponse` and the summary.
Register the handler through the existing MediatR assembly scan; no new DI beyond options.

Tests first (`TestDbContext` unit tests, pattern of `NavigationSessionMutationHandlersTests`): mixed batch; ordering by capture time; resubmitting the same batch (counters identical, outcomes echoed); a `Rejected` record retried in the same and in another batch returns the original reason (R2); an unkeyed record is not stored; duplicates inside one request; `batch_too_large`; `batch_id_conflict`; not-owner and access-lost cases; unsupported kinds including `CheckIn`/`Note`/`Photo` stored as `Rejected` with `data_type = Other`; GPS rows `is_offline_captured`, `synced_at`; `CurrentLatitude` only moves forward; expiry applied after the batch; behaviour signals only for `Applied`; counters recomputed.

Verify: Application unit (filter `OfflineSync`), Build.
DoD: every spec 4.1 request-level failure and per-record rule has a test; no coordinates in log output (assert with a capturing logger).

## T8 — Conflict list and acknowledgement

Files (new), `Features/OfflineSync/Conflicts/`: `ListOfflineSyncConflictsQuery(+Handler, Validator)` (`includeAcknowledged`, ordered by `capturedAtUtc`) and `AcknowledgeOfflineSyncConflictCommand(+Handler)` (idempotent; returns `Result`, the controller maps to `204`).

Tests first: owner only (another Traveler -> `navigation.access_denied`/`conflict_not_found`), wrong session -> not found, default hides acknowledged, `includeAcknowledged=true` shows them, double acknowledge keeps the first time, only `outcome = Conflict` rows are returned.

Verify: Application unit (filter `OfflineSync`), Build.
DoD: spec 4.2 and 4.3 covered.

## T9 — Controller, request DTOs, OpenAPI

Files (edit): `src/TripMate.Api/Controllers/V1/NavigationSessionsController.cs` (three actions: `POST {sessionId}/offline-sync`, `GET {sessionId}/offline-sync/conflicts`, `PUT {sessionId}/offline-sync/conflicts/{conflictId}/acknowledgement` returning `NoContent()` like `AcknowledgeAlert`; declared `ProducesResponseType` for 200/204/400/401/403/404/409), `src/TripMate.Api/Controllers/V1/Requests/NavigationSessionRequests.cs` (`OfflineSyncRequest`, `OfflineSyncRecordRequest` with the `type` constants). No business logic in the controller; `currentUserService.UserId` only, never a body owner.

Tests first (`tests/TripMate.Api.IntegrationTests/Navigation/`, endpoint + OpenAPI tests as the existing navigation ones): status codes and ProblemDetails shape for 400/401/403/404/409, `204` with an empty body on the first and second acknowledgement, 200 body shape (`index`, `summary`, `conflict` block), auth required, request size/limit, the OpenAPI document lists the three operations and the outcome/type values.

Verify: API non-SQL integration, Build.
DoD: contract of spec section 4 observable over HTTP.

## T10 — SQL Server integration tests

File (new): `tests/TripMate.Api.IntegrationTests/Navigation/OfflineSyncSqlServerTests.cs` (`Category=SqlServer`, uses the template database with the migration applied).
Covers what the in-memory context cannot: the unique index under **concurrent duplicate submissions** (one winner, the other replays, no 500); retry after a unique-index violation; counters after N retries; `datetime2` round trip of capture/effective times; `TripLocationLogs` rows and the forward-only `CurrentLatitude`; expiry persisted after the batch and `ReachedAtUtc <= EndedAtUtc <= ExpiresAtUtc`; a batch that mixes Applied/Conflict/Rejected persists atomically; seed-style rows coexisting; cascade delete with the session.

Verify: SQL Server integration suite **passed, not skipped**; Navigation SQL tests and UC-59 `ActiveTripDetailsSqlServerTests` unchanged and green.
DoD: idempotency proven on real SQL Server.

## T11 — Contract doc and glossary

Files: `docs/UC-70-offline-sync-api-contract.md` (new: endpoints, examples, outcome and reason tables, retry/resume guide for Mobile, what to free locally, the numbering warning); `specs/UC-13-navigate-route-spec.md` (edit the "Offline sync" row to point to this spec, and fix the "UC-72" drift note); `CONTEXT.md` (add a short "UC-70 numbering" note under the existing glossary so the two meanings are not confused).
Verify: markdown renders; links resolve. DoD: a Mobile agent can implement the queue from the contract doc alone.

## T12 — Full verification, Azure readiness, handoff

1. Build + all four suites (SQL tests passed, not skipped); `dotnet format --verify-no-changes` on the touched files only (78 pre-existing errors elsewhere, known); restore golden files; `git status` shows only UC-70 files.
2. Review pass against the spec (two-stage: spec compliance, then code quality), a short findings list in the report.
3. **Azure (needs the developer's explicit go, nothing runs automatically).** `develop` auto-deploys to Railway, so the migration runs **before** merge: `db-migrate` workflow with `dry_run=true`, read the plan (`apply`/`skip`/`BLOCKED`), then `dry_run=false` after approval; verify with read-only `sqlcmd` (columns, indexes, ledger row) in the same connection as the ledger query. Also report that `20261129_add_user_login_lockout.sql` (PR #237) was not yet in the Azure ledger on 2026-11-29.
4. Handoff outside the repo: `D:/Capstone_Project_Production/Handoff/UC-70-offline-trip-data-sync-be-handoff.md` (what UC-70 is, scope and non-goals, what is done, contract, Mobile queue requirements, open items, the numbering warning, migration status).
5. Finish the branch: present merge / PR / keep / discard; act only on the developer's choice.

---

## Plan-level decisions to confirm

| # | Decision | Proposal |
| --- | --- | --- |
| P1 | `RecordPosition` signature | `RecordPosition(lat, lng)` only; the handler compares against `MAX(recorded_at)` (spec 6 updated to match). |
| P2 | `MaxRecordsPerBatch` bounds | default 500, valid 1-2000, in `appsettings.json`. |
| P3 | Commits | one local commit per finished task, no push, no PR, until you ask. |
| P4 | Transaction scope | one transaction per batch (all-or-nothing); Mobile resumes by re-sending the same `batchId`. |
| P5 | Ordering of Mobile queue | no server-side guarantee beyond `capturedAtUtc` sort inside one batch; across batches Mobile sends oldest first. |

## Out of scope reminders

Notes, photos, activity completion, visited-POI sync, check-in logs, background jobs, Mobile/FE code, and any change to the old UC-70 emergency feature.
