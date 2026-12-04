# QA-P0-TM82-TM106-TM110 — implementation plan v1

Spec: `specs/QA-P0-TM82-TM106-TM110-spec.md` (approved). Branch:
`fix/qa-p0-tm82-tm106-tm110`, created from `origin/develop` @ `9ba045e6`. Baseline
`dotnet test tests/TripMate.Application.UnitTests` filtered to the handlers in scope: 21/21
green before any change (confirmed this session).

Two independent defects, two independent task sequences. Defect A (Tour) first, Defect D
(Payout) second — no shared files, could be done in either order, but completing one cleanly
before starting the other keeps each task's diff reviewable in isolation.

---

## Task A1 — Add the error code + failing SQL Server test for Defect A (red)

**Files:**
- `src/TripMate.Application/Features/Operator/Tours/Common/OperatorTourErrorCodes.cs` (add
  `ScheduleHasHistoricalReferences = "operator_tour.schedule_has_historical_references"`)
- New: `tests/TripMate.Api.IntegrationTests/Tours/ApprovePendingChangeScheduleRemovalSqlServerTests.cs`

**Test scenarios (both against a real `SqlServerTestDatabase`):**
1. `Approve_RemovesFutureUnsoldScheduleOmittedFromDraft_Succeeds`: seed an Approved tour with two
   future schedules (`ReservedCapacity == 0` on both), create+submit a pending-change whose
   `SchedulesJson` carries only one of the two ids, approve it as Staff — expect `Result.IsSuccess`
   and the dropped schedule's row gone from `commerce.TourSchedules`. This reproduces today's
   `InvalidOperationException` crash (today: red).
2. `Approve_RemovingScheduleStillReferencedByBooking_FailsWithHistoricalReferencesCode`: same
   setup, but seed a `Bookings` row pointing at the schedule being dropped (any status) — expect
   `Result.IsFailure` with code `ScheduleHasHistoricalReferences`, and the schedule row still
   present afterward (today: throws `InvalidOperationException` instead of a clean `Result`
   failure — red).

**Verify:** `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~ApprovePendingChangeScheduleRemoval"` — both new tests fail (scenario 1 throws, scenario 2 throws instead of
returning a typed failure). Confirms the tests actually exercise the bug before any fix.

**Definition of done:** error code constant added; two new tests exist and both fail for the
reason described above (not for an unrelated compile/setup error).

---

## Task A2 — Fix `ApprovePendingChangeCommandHandler` (green)

**Files:**
- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Approve/ApprovePendingChangeCommandHandler.cs`

**Change:** before calling `tour.ApplyPendingChange(...)` (current line ~123):
1. Compute `removableScheduleIds` = ids of `tour.Schedules` where `StartAtUtc > now`,
   `ReservedCapacity == 0`, and `Id` not in the proposed payload's schedule ids (same predicate
   `ReconcileSchedules` uses — duplicated here deliberately since the domain method has no DB
   access; add a one-line comment pointing at `Tour.ReconcileSchedules` so the two predicates are
   kept in sync if either changes).
2. If `removableScheduleIds` is non-empty, check `dbContext.Bookings.AnyAsync(b =>
   removableScheduleIds.Contains(b.TourScheduleId))` OR
   `dbContext.EmergencyTourCancellationOperations.AnyAsync(o =>
   removableScheduleIds.Contains(o.TourScheduleId))`. If true, return
   `Result.Failure<PendingChangeDecisionResponse>(OperatorTourErrorCodes.ScheduleHasHistoricalReferences,
   "A dropped schedule is still referenced by a booking or cancellation record and cannot be removed.")`
   — no mutation, transaction rolls back naturally (same as every other early-return in this
   handler).
3. Otherwise, delete `TourDepartureCreateOperations` where `ScheduleId` is in
   `removableScheduleIds`, and `WeatherSafetyReviews` where `TourScheduleId` is in
   `removableScheduleIds`, then `await dbContext.SaveChangesAsync(transactionCancellationToken)` —
   fold this into the existing "Phase 1" flush (line ~120) so there's still exactly one extra
   round-trip, not two.
4. Correct the stale comment at lines 110-116 ("Schedules are excluded... never destroying a row
   that still exists") to describe what actually happens now.
5. Fix the existing unit test file `ApprovePendingChangeCommandHandlerTests.cs` only if this
   change breaks any of its 21 passing cases (expected: it shouldn't, since none of them currently
   exercise schedule removal with a mocked `Bookings`/`EmergencyTourCancellationOperations` set —
   confirm by reading the file, don't guess).

**Verify:**
- `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~ApprovePendingChangeScheduleRemoval"` — both Task A1 tests now pass.
- `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~ApprovePendingChange"` — still 21/21 (no regression).

**Definition of done:** both new SQL tests green; existing unit tests unchanged and green; stale
comment corrected.

---

## Task A3 — Review Task A1+A2 against spec §1

Re-read the diff against spec.md §1.2 step-by-step. Confirm: domain `Tour.ReconcileSchedules` is
untouched (per spec decision); error code has no MSG number (per confirmed decision); past-dated
schedules are still never considered for removal (the `StartAtUtc > now` predicate preserves
TM-82 spec §6.5's existing guarantee — add a quick regression check only if not already covered
by an existing passing test, don't duplicate one that exists). Classify any finding
Critical/Minor per AGENTS.md §1.2.5 before moving to Defect D.

---

## Task D1 — Add the `ROWVERSION` migration (red infra, no app code yet)

**Files:**
- New: `database/migrations/20261204_payout_batch_rowversion.sql` — idempotent, guarded by
  `IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'payment.PayoutBatch')
  AND name = 'row_version')`, adds `row_version ROWVERSION NOT NULL`. Follow this folder's
  existing header/SET ANSI_* preamble convention (see
  `20261108_daily_payout_settlement_foundation.sql` lines 1-28 for the template).
- New: `tests/TripMate.Api.IntegrationTests/Payouts/PayoutBatchRowVersionMigrationSqlServerTests.cs`
  — `[SqlServerFact]`, asserts the migration is idempotent (run twice, no error) and the column
  exists with `TYPE_NAME = 'timestamp'`.

**Verify:** `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~PayoutBatchRowVersionMigration"` — green (this task only adds schema + a schema-shape test, no behavior
change yet, so it should pass immediately once the SQL script is correct).

**Definition of done:** migration script runs twice without error against a fresh
`SqlServerTestDatabase`; column shape test passes.

---

## Task D2 — Map the concurrency token + failing concurrency test (red)

**Files:**
- `src/TripMate.Domain/Entities/PayoutBatch.cs` (add a `byte[] RowVersion` property —
  private setter, following this entity's existing encapsulation style)
- `src/TripMate.Infrastructure/Persistence/Configurations/PayoutBatchConfiguration.cs` (map
  `row_version` with `.IsRowVersion()`)
- New: `tests/TripMate.Api.IntegrationTests/Payouts/PayoutBatchConcurrencySqlServerTests.cs`

**Test scenario:** seed a `SettlementFailed` `PayoutBatch`; load it into two separate
`DbContext` instances (simulating two concurrent requests); call `batch.MarkResolved(...)` on
both and `SaveChangesAsync` the first (succeeds), then the second — expect
`DbUpdateConcurrencyException` on the second (today: red, since no token exists yet — this
confirms the test actually detects the missing token before Task D2's config change, then
confirms the config change fixes it once applied; run it once before the config edit to see it
NOT throw, documenting the before-state in the task's verification note, then once after).

**Verify:** `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~PayoutBatchConcurrency"` — green after the config change.
Also: `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~PayoutBatch"` — still green (PayoutBatchTests.cs, 's domain-level tests don't touch EF mapping).

**Definition of done:** `RowVersion` mapped; concurrency test demonstrably red-then-green (note
both runs in the task's own commit message or review notes, not just the final green state).

---

## Task D3 — Close the gateway-before-write gap in Retry (green for the double-send race)

**Files:**
- `src/TripMate.Application/Features/Payouts/DailySettlement/DailyPayoutRetrySweepProcessor.cs`
  (`ManualRetryAsync`)
- `src/TripMate.Application/Features/Payouts/DailySettlement/Admin/RetryFailedPayoutBatchCommand.cs`
  (`RetryFailedPayoutBatchCommandHandler.Handle`)
- New or extended: `tests/TripMate.Api.IntegrationTests/Payouts/RetryFailedPayoutBatchConcurrencySqlServerTests.cs`

**Change:**
1. Split `ManualRetryAsync` into two phases. Phase 1 (claim): re-read the eligibility checks
   (`IsOperatorLockedAsync`, `HasBeneficiaryBankAccountAsync`), do the PD-7a `gateway.LookupAsync`
   (this is a read against the gateway, not a state mutation, so it stays before the claim — only
   the *send* needs to move after a committed claim), and if resending is still needed call
   `batch.Retry(nowUtc)` then `await db.SaveChangesAsync(ct)` immediately — this is the point
   where a concurrent second caller's own `SaveChangesAsync` will throw
   `DbUpdateConcurrencyException` on the `row_version` mismatch. Phase 2 (send): only after that
   save commits, call `gateway.SendAsync(...)` and the existing post-send state transitions
   (`MarkSettled`/`MarkFailed`) + a second `SaveChangesAsync`.
2. In `RetryFailedPayoutBatchCommandHandler.Handle`, wrap the call to `ManualRetryAsync` so a
   `DbUpdateConcurrencyException` from Phase 1 is caught and mapped to a new failure —
   reuse `DailyPayoutErrorCodes.NotFailed`/`NotFailedMessage` (the batch is no longer
   `SettlementFailed` by the time this request's write would apply, which is exactly what that
   error already communicates) rather than inventing a third payout error code.
3. `AttemptAsync` (the automatic sweep path) gets the same Phase 1/Phase 2 split for consistency,
   since it shares `MarkProcessing`/send/post-send with the manual path and a future sweep-vs-manual-retry
   race is the same bug under a different trigger — confirm with a quick re-read of `SweepAsync`
   whether its own `SaveChangesAsync` batching (line 70, saves once after the whole loop) needs
   adjusting too; if `AttemptAsync` now saves internally per-batch, `SweepAsync`'s trailing
   `SaveChangesAsync` becomes redundant for the batches it touched but harmless (EF no-ops on an
   unchanged change set) — verify this rather than assuming it, and simplify only if proven safe.

**Test scenario:** seed a `SettlementFailed` batch with a fake `IPayoutTransferGateway` that
blocks on `SendAsync` until released (or records call count); fire two concurrent
`RetryFailedPayoutBatchCommand` handler invocations against separate `DbContext`s; assert
`gateway.SendAsync` was called exactly once, and exactly one of the two results is
`Result.IsSuccess` or both resolve but only one actually sent (the other gets the mapped
`NotFailed` failure).

**Verify:** `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~RetryFailedPayoutBatchConcurrency"` — green.
`dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~RetryFailedPayoutBatch|FullyQualifiedName~DailyPayoutRetrySweepProcessor"` — no regression.

**Definition of done:** concurrency test green; exactly one gateway send proven under race;
existing sweep/manual-retry unit tests unaffected (or updated if their mocked `IApplicationDbContext`
needs an extra `SaveChangesAsync` call expectation — check, don't assume).

---

## Task D4 — Review Task D1–D3 against spec §2, full regression pass

Re-read the diff against spec.md §2. Confirm `MarkPayoutBatchResolvedCommandHandler`'s existing
`catch (DbUpdateConcurrencyException)` (already in the codebase, untouched) is now actually
reachable — add the Retry-vs-Resolve race test called for by spec §3 acceptance criterion 5 if
Task D2/D3's tests don't already cover it as a side effect (check before writing a new one).
Classify findings per AGENTS.md §1.2.5.

**Final full verification for the whole branch:**
```
dotnet build
dotnet test tests/TripMate.Application.UnitTests
dotnet test tests/TripMate.Infrastructure.UnitTests
dotnet test tests/TripMate.Api.IntegrationTests --filter "Category=SqlServer"
```
All green, zero skips introduced, zero regressions in previously-passing tests.

---

## Finishing the branch

Per AGENTS.md §5.1 and the developer's explicit instruction for this round: commit locally on
`fix/qa-p0-tm82-tm106-tm110` after each task (conventional commit format, §5.2), run the full
verification above once at the end, then **stop** — do not push, do not open a PR. Report back
per-task as each completes; the developer pushes and opens the PR themselves once satisfied.
