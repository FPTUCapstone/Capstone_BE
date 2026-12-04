# TM-82 Amendment 1 — atomic implementation plan (BE)

Status: **DRAFT — awaiting developer approval** (no code written).
Spec: `specs/TM-82-amendment-1-spec.md` (D1/D2 as recommended). Branch: `fix/tm82-draft-approve-503`.

## Design (fixes the open "how")

Domain stays free of persistence knowledge:
- `Tour.ApplyPendingChange(..., IReadOnlyCollection<long>? protectedScheduleIds = null)`: a live schedule
  that is omitted from the draft is pruned only when `ReservedCapacity == 0`, `StartAtUtc > now` **and**
  `Id ∉ protectedScheduleIds`. Default `null` = nothing protected (existing callers/tests unchanged).
- Handler loads the referenced ids with one query per table (4 queries, set-based, scoped to the tour's
  omitted-candidate ids), passes them in, then — after `ApplyPendingChange` — explicitly
  `dbContext.TourSchedules.Remove(...)` every schedule that was in the pre-call snapshot but is no longer in
  `tour.Schedules` (same pattern as `UpdateTourDraftCommandHandler`). This is what the production 500 lacks.
- Error mapping inside the transaction lambda: domain `ArgumentException`/`InvalidOperationException` →
  `Result.Failure(InvalidState)`; `DbUpdateException` → `ServiceUnavailable` (MSG127) + `LogError`.
  `ExecuteInSerializableTransactionAsync` must roll back on a returned failure — verify in Task 1.

## Tasks (one at a time, Red → Green → Refactor; each ends with the listed command)

### Task 1 — Baseline + read helpers
- Confirm `dotnet test` green on the branch before touching code; confirm how
  `ExecuteInSerializableTransactionAsync` treats a returned `Result.Failure` (rollback or commit) and how
  `UpdateTourDraftCommandHandler` maps persistence errors (copy its error codes).
- Verify: `dotnet test tests/TripMate.Application.UnitTests`. DoD: baseline recorded in the handoff.

### Task 2 — RED: reproduce the production 500 (AC1)
- File: `tests/.../PendingChanges/ApprovePendingChangeCommandHandlerTests.cs`. Seed a second future
  zero-sold schedule, draft omits it, approve → assert success and the schedule row gone.
- Verify: test **fails** on current code (expected InvalidOperationException/association severed; if the
  in-memory test DB does not enforce it, switch the test to the real SQL Server fixture used by the
  integration tests and record why). DoD: failing output captured.

### Task 3 — GREEN: explicit removal
- Files: `Approve/ApprovePendingChangeCommandHandler.cs` (snapshot + `TourSchedules.Remove`).
- Verify: Task 2 test passes; existing 8 tests still green. DoD: minimal code only.

### Task 4 — RED→GREEN: protect referenced schedules (AC2, AC3)
- Tests: omitted schedule referenced by `TourDepartureCreateOperation`, by a cancelled `Booking`
  (also cover `WeatherSafetyReview`, `EmergencyTourCancellationOperation` via a theory) → approve succeeds,
  schedule kept.
- Code: `Tour.ApplyPendingChange` new optional `protectedScheduleIds`; handler loads referenced ids.
- Domain unit tests in `TripMate.Domain.UnitTests` for the new parameter (null = unchanged behaviour).
- Verify: new tests + `dotnet test tests/TripMate.Domain.UnitTests`.

### Task 5 — RED→GREEN: past / sold schedules regression (AC4)
- Test only (behaviour exists): omitted past schedule and omitted schedule with sold slots are kept.

### Task 6 — RED→GREEN: error mapping (AC5, AC6)
- AC5: draft with zero itinerary items → 4xx failure result, change set still `PendingReview`, tour untouched.
- AC6: `SaveChangesAttemptFailureFactory` throws `DbUpdateException` → MSG127/503 result, nothing applied,
  Error log emitted (use a capturing logger).
- Code: try/catch in the handler per the spec §3.1; never swallow `OperationCanceledException`.

### Task 7 — Refactor + review + full gate
- Two-pass self-review against spec and plan (severity-classified; Critical blocks).
- Verify: `dotnet build`, full `dotnet test`, `git diff --check`. Update the spec/plan status and the
  handoff (ticket, branch, SHA, test results, missing evidence = production re-approval of draft #2).

## Finishing
Do not merge/push/open a PR unprompted (AGENTS.md §1.6). After Task 7, present: merge / PR / keep / discard.
Production verification (re-approve draft #2 on tour 205) is a deployment step owned by the developer.
