# TM-82 Amendment 1 — Approving a draft version that omits a future schedule (BE)

Status: **Approved by the developer (D1/D2 as recommended); implemented on branch `fix/tm82-draft-approve-503`** — see the "Implementation notes" section at the end.
Parent spec: `specs/TM-82-spec.md` (§3 point D, §5.7). Branch: `fix/tm82-draft-approve-503` (from `origin/develop` fc6f8293).
Platform: Backend only. No new endpoint, no DTO change, no schema change.

## 1. Problem (verified on production, 2026-12-04)

`POST /api/v1/admin/tours/pending-changes/2/approve` returns **500** (Web proxy shows 503 / MSG127).

Evidence (production, Staff token): draft #2 for tour 205 carries schedule 628 only; the live tour has
schedules 628 (past, 2 sold) and 629 (future, `ReservedCapacity = 0`, not in the draft).

Root cause, confirmed in code:
- `Tour.ReconcileSchedules` removes schedule 629 from the in-memory `_schedules` collection
  (`Tour.cs`, `removable` list — matches TM-82 §3 D: a future schedule with zero sold slots is prunable).
- `Tour → TourSchedules` is `DeleteBehavior.NoAction` with a required `tour_id`
  (`TourConfiguration.cs:137-140`) and `ApprovePendingChangeCommandHandler` never calls
  `dbContext.TourSchedules.Remove*`. EF Core throws `InvalidOperationException` ("association … severed")
  on `SaveChangesAsync` → `ExceptionHandlingMiddleware` → 500.
- The handler has no error mapping, so any domain/persistence exception becomes an opaque 500
  (the first-time approval handler already maps persistence failure to MSG127 on purpose).
- Existing `ApprovePendingChangeCommandHandlerTests` (8) never omit a schedule, so they could not catch it.

## 2. Decisions needed from the developer

| # | Question | Recommended |
|---|---|---|
| D1 | A future, zero-sold schedule is **omitted** from the draft. Delete it? | **Delete only when nothing references it; if anything references it, keep it** (see §3.2). |
| D2 | Referenced + omitted: silent keep, or reject the approval? | **Silent keep** (the approval still succeeds; the schedule stays live). |

Why D1/D2: schedules can be referenced by `commerce.Bookings` (any status, including cancelled),
`commerce.EmergencyTourCancellationOperations`, `trip.WeatherSafetyReviews` and
`commerce.TourDepartureCreateOperations` — all with `NO ACTION` FKs to `commerce.TourSchedules`.
A departure added through "Add Departure" after the draft was created is also absent from the draft and
has a `TourDepartureCreateOperations` row; deleting it on approval would silently destroy an
operator-created departure. Keeping referenced rows prevents both FK violations and that data loss.
(Alternative, not recommended: null `TourDepartureCreateOperations.schedule_id` then delete — loses the
idempotency link.)

## 3. Required behaviour

### 3.1 Approval never ends in an unexplained 500
`ApprovePendingChangeCommandHandler` must map outcomes inside the serializable transaction:
- Domain validation failures from `Tour.ApplyPendingChange` (`ArgumentException`,
  `ArgumentOutOfRangeException`, `InvalidOperationException`) → `Result.Failure` with a 4xx code
  (`OperatorTourErrorCodes.InvalidState`/new `PendingChangeInvalid`, message not leaking internals),
  transaction rolled back, change set stays `PendingReview`.
- Persistence failure (`DbUpdateException`, deadlock after the existing retry convention) →
  `OperatorTourErrorCodes.ServiceUnavailable` (MSG127, 503), **logged at Error with the draft id and tour id**.
- Cancellation is never swallowed.

### 3.2 Schedule reconciliation on approve
Let `removable` = live schedules with `Id ∉ proposed ids`, `ReservedCapacity == 0`, `StartAtUtc > now`
(unchanged rule from §3 D). For each:
- not referenced by any of the four tables above → `dbContext.TourSchedules.Remove(schedule)` explicitly
  (same pattern as `UpdateTourDraftCommandHandler`);
- referenced → stays in `Tour.Schedules` untouched.
Past schedules and schedules with sold slots are never removed (unchanged).
The reference check is one set-based query per approval (no N+1).

### 3.3 Audit / notification
Unchanged: one `TourPendingChangeApproved` audit row, operator notification after commit.
When schedules were pruned or kept-because-referenced, log at Information (ids only, no PII).

## 4. Acceptance criteria (each becomes a failing test first — AGENTS.md §1.4)

Added to `ApprovePendingChangeCommandHandlerTests` (real SQL Server fixture, same as the existing 8):
1. Draft omits a future zero-sold schedule with no references → approve succeeds, schedule row is gone,
   other schedules and `ReservedCapacity` untouched. **(reproduces the production 500 first)**
2. Same, but a `TourDepartureCreateOperations` row references it → approve succeeds, schedule kept.
3. Same, but a cancelled `Booking` references it → approve succeeds, schedule kept.
4. Draft omits a past schedule / a schedule with sold slots → kept (regression of §3 D).
5. Domain validation failure (e.g. draft has zero itinerary items) → 4xx failure result, status stays
   `PendingReview`, nothing applied.
6. Injected `DbUpdateException` → MSG127/503 result, nothing applied, Error log emitted.

Gate before reporting done: `dotnet test` (full), `dotnet build`, `git diff --check`. Any skipped test is
reported with the reason.

## 5. Out of scope
- Schema changes / migrations (none needed; `20261202` and `20261203` were already applied to production by
  workflow run 47301102744).
- Web changes (see the FE amendment).
- Making "Add Departure" aware of an open draft version (separate decision; D1/D2 make it safe meanwhile).

## 6. Implementation notes (deviations from the draft above, decided while coding)

- Only `ArgumentException` (incl. `ArgumentOutOfRangeException`) from `Tour.ApplyPendingChange` is mapped to
  `PendingChangeReviewPrerequisitesMissing` (HTTP 400, existing code, no new MSG number invented).
  `InvalidOperationException` is deliberately **not** caught: EF's "association severed" is also an
  `InvalidOperationException`, and masking it would hide exactly this class of bug; the existing
  `Tm82_DecisionAuditFailureKeepsTourAndPendingState` test (unexpected exception => 500, rollback) stays valid.
- `DbUpdateException` on the final save => `ServiceUnavailable` (MSG127 => HTTP 503) + `LogError`.
- The handler now uses `ExecuteInSerializableResultTransactionAsync`: the previous plain transaction variant
  commits whatever was saved when a failure `Result` is returned, which after Phase 1 (children deleted)
  would have lost the old destinations/itinerary. The Result variant rolls back.
- A pre-check before Phase 1 rejects a stored draft with zero itinerary items or zero schedules
  (acceptance criterion 5) without touching any data.
- Verification limits: no SQL Server was available locally (no Docker, no connection string), so every
  `[SqlServerFact]` is skipped here, including the new
  `Tm82_ApprovePersistenceFailureReturnsMsg127AndKeepsPendingState`. Rollback-after-persistence cannot be
  exercised by `TestDbContext` (it throws `NotSupportedException` by design), so the real-rollback path of the
  Result transaction is covered only by that SQL Server test, which must be run in CI.
- `TestDbContext` now mirrors `TourConfiguration`'s `NoAction` for Tour -> Schedules, which is what lets the
  unit test reproduce the production error ("association ... has been severed").
