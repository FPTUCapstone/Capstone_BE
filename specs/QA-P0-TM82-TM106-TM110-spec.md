# QA-P0-TM82-TM106-TM110 — spec v1

Fixes two P0 defects found during the 2026-12-04 acceptance audit of TM-82/TM-106 (Tour
lifecycle) and TM-110 (Review Failed Payout Settlement). Both are regressions/gaps in already-
shipped, Done tickets, not new features. This spec covers only these two defects — no other
finding from the audit is in scope here.

## 0. Sources verified this session (before writing this spec)

- `src/TripMate.Domain/Entities/Tour.cs:569-601` (`ReconcileSchedules`) — read in full.
- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Approve/ApprovePendingChangeCommandHandler.cs` — read in full.
- `src/TripMate.Infrastructure/Persistence/Configurations/TourScheduleConfiguration.cs`,
  `BookingConfiguration.cs`, `EmergencyTourCancellationOperationConfiguration.cs`,
  `WeatherSafetyReviewConfiguration.cs`, `TourDepartureCreateOperationConfiguration.cs` — read in
  full; confirmed all four FKs into `TourSchedules` are `NoAction`/`Restrict` with a required
  (non-nullable) `TourScheduleId`/`ScheduleId` column.
- `origin/fix/qa-acceptance-tm77-tm98-tm106` (PR #256, SHA `85b90101`) diff against
  `origin/develop` (SHA `9ba045e6`) — confirmed it only touches
  `DeleteOperatorTourCommandHandler` (tour deletion) and does **not** touch
  `ApprovePendingChangeCommandHandler` or `Tour.ReconcileSchedules`. No overlap with this fix.
- `specs/TM-82-spec.md` §3 point D, §6.4, §6.5 — confirmed the original business decision: a
  **past**-departure schedule is always immutable/never removable. A **future**, unsold
  (`ReservedCapacity == 0`) schedule omitted from a resubmitted draft **is** intended to be
  removable under BR-61 — the bug is in how that removal is carried out, not in the business
  rule itself.
- `src/TripMate.Domain/Entities/PayoutBatch.cs` (full), `PayoutBatchConfiguration.cs` (full),
  `RetryFailedPayoutBatchCommand.cs`, `MarkPayoutBatchResolvedCommand.cs`,
  `DailyPayoutRetrySweepProcessor.cs` (full) — read in full.
- `database/migrations/20261108_daily_payout_settlement_foundation.sql:49-67` — confirmed
  `payment.PayoutBatch` has no `rowversion`/concurrency column today.

## 1. Defect A — Approve Pending-Change can crash deleting a future unsold schedule (TM-82/TM-106)

### 1.1 Root cause

`ApprovePendingChangeCommandHandler.cs:110-116` carries a comment asserting "Schedules are
excluded: ApplyPendingChange reconciles them in place by id, never destroying a row that still
exists" — this is false. `Tour.ApplyPendingChange` (line 561) calls `ReconcileSchedules`
(`Tour.cs:569-601`), which does `_schedules.Remove(schedule)` (line 583) for every tracked
`TourSchedule` that is future-dated, has `ReservedCapacity == 0`, and has no matching id in the
proposed payload. This is a real, tracked EF Core entity removal from a required collection.

Two independent failure modes follow:

1. **EF Core change-tracker failure (always, regardless of DB state).** `TourSchedules.TourId` is
   a required (non-nullable) FK (`TourScheduleConfiguration.cs:22-24`, `IsRequired()`) configured
   `DeleteBehavior.NoAction` on the `Tour` relationship. Removing a child from a
   `.WithMany(tour => tour.Schedules)` collection while it's tracked makes EF Core attempt to sever
   the relationship by nulling the required FK, which EF Core itself rejects before any SQL is even
   sent — `SaveChangesAsync` throws `InvalidOperationException` ("the relationship... has been
   severed but the foreign key... cannot be set to null").
2. **SQL FK violation (if the entity were instead detached/deleted directly).** Even if the removal
   mechanics were fixed to issue an explicit `DbSet.Remove`, the row can still be referenced by
   `Bookings.tour_schedule_id`, `EmergencyTourCancellationOperations.tour_schedule_id`,
   `WeatherSafetyReviews.tour_schedule_id`, or `TourDepartureCreateOperations.schedule_id` — all
   `NoAction`/`Restrict`, all required — causing SQL Error 547 on delete.

### 1.2 Fix shape (confirmed pattern, mirrors PR #256's `DeleteOperatorTourCommandHandler`)

Move schedule removal out of the pure-domain `ReconcileSchedules` (which cannot query the
database) and into the Application-layer handler, which can:

1. In `ApprovePendingChangeCommandHandler`, before calling `tour.ApplyPendingChange(...)`:
   compute the same "removable" set `ReconcileSchedules` would compute (future-dated,
   `ReservedCapacity == 0`, id not present in the proposed payload) directly against
   `tour.Schedules` (already loaded).
   - If that set is empty, proceed exactly as today.
2. For a non-empty removable set, check whether any of its schedule ids are referenced by
   `Bookings` or `EmergencyTourCancellationOperations` (the two **historical** NO ACTION
   referrers — mirrors PR #256's `hasHistoricalReferences` check for tour deletion). If so, fail
   the approval with a new, explicit error (`OperatorTourErrorCodes.ScheduleHasActiveBookings`,
   reusing the existing MSG143 code is wrong semantically since this isn't a capacity reduction —
   introduce `operator_tour.schedule_has_historical_references` / a new MSG, see open question
   below) rather than letting EF Core or SQL fail opaquely.
3. For ids that pass that check, delete the `TourDepartureCreateOperations` and
   `WeatherSafetyReviews` rows referencing them (the two **operational** NO ACTION referrers) and
   flush (`SaveChangesAsync`) — same ordering PR #256 uses for tour deletion.
4. Only then call `tour.ApplyPendingChange(...)` (which still internally removes the schedule from
   the in-memory collection via `ReconcileSchedules` — now safe, since nothing else references it
   and the FK can be nulled/the row deleted cleanly within the same unit of work).

`Tour.ReconcileSchedules` itself is not changed — it already encodes the correct business rule
(future + unsold + omitted ⇒ removed). Only the handler gains the missing pre-flight checks.

### 1.3 Decision (confirmed by developer)

- **Error code for "removable schedule still has historical references" (step 2):** new internal
  error code `operator_tour.schedule_has_historical_references`, following the same pattern as
  the majority of `OperatorTourErrorCodes` entries (a slug + a plain English message written
  directly in the handler) — **no new MSG catalog number**, so no SRS/MSG document update is
  needed. This mirrors e.g. `ScheduleNotOwnedByTour`, `InvalidScheduleDate`,
  `PendingChangeReviewPrerequisitesMissing`, none of which carry an MSG number either. The error
  still returns a clear `ProblemDetails` body (code + message) for the API consumer/console log;
  it just isn't a documented MSG-numbered string shown verbatim in the SRS.
- Confirms scope: this spec does **not** touch the other TM-82/TM-106 P1 findings (A-02..A-18 in
  the audit report) — those are separate tickets/specs if you want them picked up next.

## 2. Defect D — PayoutBatch Retry/Resolve race condition (TM-110)

### 2.1 Root cause

`payment.PayoutBatch` has no optimistic-concurrency column (`PayoutBatchConfiguration.cs:9-36`:
no `IsConcurrencyToken()` anywhere). Despite this, `MarkPayoutBatchResolvedCommandHandler.cs:54-62`
already catches `DbUpdateConcurrencyException` around its `SaveChangesAsync` call — i.e. the code
was written assuming a concurrency token exists, but the token was never actually configured. This
is a configuration gap, not a deliberate design choice.

Consequences, confirmed by reading the full request path:

1. **Double-send.** `RetryFailedPayoutBatchCommandHandler.Handle` (`RetryFailedPayoutBatchCommand.cs:28-65`)
   has no transaction wrapper. It loads `batch` (line 34-36), checks `batch.Status ==
   SettlementFailed` (line 40), then calls `ManualRetryAsync` (`DailyPayoutRetrySweepProcessor.cs:166-215`),
   which calls `gateway.LookupAsync`/`gateway.SendAsync` (real network I/O to the payment gateway)
   **before** `batch.Retry(nowUtc)` + `SaveChangesAsync` ever run (`SaveChangesAsync` is only
   called back in the command handler, line 55). Two concurrent Retry requests for the same batch
   both read `SettlementFailed`, both pass the guard, both call the gateway — two real transfers.
2. **Retry-vs-Resolve last-writer-wins.** With no concurrency token, if a Retry and a Resolve for
   the same batch race, whichever `SaveChangesAsync` commits last silently overwrites the other's
   `Status` (e.g. a just-`Settled` batch gets overwritten back to `Resolved`), with no exception
   and no audit trail of the lost update.

### 2.2 Fix shape

Two changes needed together — a concurrency token alone does not stop the double-send, because
the gateway call happens before any write:

1. **Database migration** (new idempotent SQL script under `database/migrations/`, following this
   repo's Database-First policy, §3.1 AGENTS.md): add a `rowversion`/`timestamp` column to
   `payment.PayoutBatch` (e.g. `row_version ROWVERSION NOT NULL`), guarded by
   `IF NOT EXISTS (...)` as the existing migrations in this folder do.
2. **EF configuration**: map that column in `PayoutBatchConfiguration.cs` with
   `.IsRowVersion()` (or `.IsConcurrencyToken()` if a plain column is preferred instead of SQL
   Server `ROWVERSION` — needs your call, see open question).
3. **Close the gateway-before-write gap**: in both `RetryFailedPayoutBatchCommandHandler` and
   `AttemptAsync`/`ManualRetryAsync`, ensure the batch is persisted in `Processing` status (via
   `SaveChangesAsync`) **before** the gateway is ever called, not after. This makes the row-version
   bump happen at the moment of commit-to-"in flight", so a second concurrent Retry attempting the
   same `SaveChangesAsync` (moving `SettlementFailed` → `Processing`) fails with
   `DbUpdateConcurrencyException` on the row-version mismatch *before* it ever reaches the gateway.
   This likely requires wrapping `ManualRetryAsync`'s state transition + first save in
   `ExecuteInSerializableTransactionAsync` (the pattern already used by
   `ApprovePendingChangeCommandHandler`), splitting it into: (a) transactional claim
   (`SettlementFailed` → `Processing`, committed), then (b) gateway call + final state transition
   + second save, with the existing `DbUpdateConcurrencyException` catch in
   `MarkPayoutBatchResolvedCommandHandler` (and a new one added to the Retry handler) turning a
   lost race into a clean 409, not silent data loss.
4. `MarkPayoutBatchResolvedCommandHandler` needs no structural change — it already catches
   `DbUpdateConcurrencyException`; once the token actually exists, that catch becomes effective.

### 2.3 Decisions (confirmed by developer)

- **Row-version column type: `ROWVERSION`** (SQL Server binary, auto-incrementing, no manual bump
  logic needed) — confirmed.
- **Claim-then-call restructuring (step 3)** is accepted: the batch will visibly flip to
  `Processing` and commit *before* the gateway responds, rather than only after. This matches
  UC-73's "the system submits the transfer once" flow and is the only way to make the second
  concurrent request fail before it reaches the gateway.
- Out of scope for this spec: `Capstone_FE` PR #247 already removed the
  `/admin/payout-settlements/**` UI pages — whether that FE scope decision stands is a separate,
  non-BE question raised in the audit report, not something this spec addresses.

## 3. Acceptance criteria

1. Approving a pending-change that drops a future, unsold schedule with no historical references
   succeeds (200) and the schedule is gone from the live tour — no `InvalidOperationException`,
   no SQL 547.
2. Approving a pending-change that drops a future, unsold schedule which still has a
   (cancelled/expired) `Booking` or an `EmergencyTourCancellationOperations` row pointing at it
   fails with a clear, explicit error — not an unhandled exception.
3. A new SQL Server integration test (or equivalent) covers both 1 and 2 against a real database,
   not just the in-memory/mocked `IApplicationDbContext`.
4. Two concurrent `RetryFailedPayoutBatchCommand` calls against the same `SettlementFailed` batch
   result in exactly one gateway `SendAsync` call and one of the two requests receiving a clean
   failure/409 — never two sends.
5. A `RetryFailedPayoutBatchCommand` racing a `MarkPayoutBatchResolvedCommand` against the same
   batch results in one winner and one `DbUpdateConcurrencyException`-mapped failure — never a
   silent overwrite.
6. `dotnet test` stays green; no regression in existing `ApprovePendingChangeCommandHandlerTests`,
   `RetryFailedPayoutBatchCommand`/`DailyPayoutRetrySweepProcessor` tests, or any Payout/Tour
   integration suite.

## 4. Out of scope

- All P1/P2/P3 findings from the 2026-12-04 audit report other than Defect A and Defect D above.
- The FE `/admin/payout-settlements` page removal question (PR #247).
- `Capstone_BE` PR #256 and PR #252 — neither is touched or merged by this work.
