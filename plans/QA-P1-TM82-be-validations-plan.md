# QA-P1-TM82-be-validations — implementation plan v1

Spec: `specs/QA-P1-TM82-be-validations-spec.md` (self-confirmed, no open questions remain —
every "pending confirmation" item was resolved by reading the current code this session).
Branch: `fix/qa-p1-tm82-be-validations`, created from `origin/develop` @ `0f8761a0` (includes
PR #264 and PR #267). A-09 requires no BE change (spec §3.2) and is not a task below.

---

## Task 1 — Save/Submit FK existence + bound validation (A-02)

**Files:**
- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Save/SavePendingChangeCommandValidator.cs`
- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Save/SavePendingChangeCommandHandler.cs`
- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Submit/SubmitPendingChangeCommandHandler.cs`
- New: `tests/TripMate.Api.IntegrationTests/Tours/PendingChangeFkValidationSqlServerTests.cs`

**Validator changes** (mirroring `CreateTourPackageCommandValidator`'s confirmed bounds, spec §1.3):
1. `DurationDays`: `InclusiveBetween(1, 365)` (currently just `GreaterThan(0)`).
2. Schedule `TotalCapacity`: `InclusiveBetween(1, 10_000)` (currently just `GreaterThan(0)`).
3. Schedule `AdultPrice`/`ChildPrice`/`InfantPrice`: add `.LessThanOrEqualTo(9_999_999_999.99m)`
   alongside the existing `GreaterThan(0)`/`GreaterThanOrEqualTo(0)` rules.
4. Schedule `MeetingLatitude`/`MeetingLongitude`: `InclusiveBetween(ExplorePoisQuery.MinLatitude,
   ExplorePoisQuery.MaxLatitude)` / `InclusiveBetween(ExplorePoisQuery.MinLongitude,
   ExplorePoisQuery.MaxLongitude)`, each `.When(value => value.MeetingLatitude.HasValue)` /
   `.When(value => value.MeetingLongitude.HasValue)`.
5. No two schedules share a non-null `ScheduleId`; no two schedules share the same `StartAtUtc` —
   add as `RuleFor(command => command.Schedules).Must(...)` predicates at the command level
   (mirrors the existing itinerary day/sequence uniqueness rule a few lines below in the same file).

**Handler changes** (both `SavePendingChangeCommandHandler` and `SubmitPendingChangeCommandHandler`):
6. Before persisting, if `request.CategoryId`/the stored draft's `CategoryId` is set, check
   `dbContext.PoiCategories.AnyAsync(c => c.Id == categoryId)` (confirm the exact DbSet/entity
   name and any `IsActive`-equivalent flag by reading `PoiCategory.cs` first — do not guess).
   Fail with `OperatorTourErrorCodes.CategoryNotFound` if missing.
7. Check every itinerary item's `PoiId` exists and is `Active`
   (`dbContext.PointsOfInterest.AnyAsync(p => p.Id == poiId && p.Status == PointOfInterestStatus.Active)`
   — confirm exact enum name by reading `PointOfInterest.cs`/`PointOfInterestStatus.cs` first).
   Fail with `OperatorTourErrorCodes.PoiNotFound` if any fails.
8. Both checks run inside the existing `ExecuteInSerializableTransactionAsync` block, placed
   right after the existing `DestinationNotFound` check in `SavePendingChangeCommandHandler`
   (same pattern, same transaction) and right after `IsReadyForReview` in
   `SubmitPendingChangeCommandHandler`.

**Test scenarios** (SQL Server, real DB):
- Save with a nonexistent `CategoryId` → 400 `CategoryNotFound`.
- Save with an itinerary `PoiId` that is `Inactive` → 400 `PoiNotFound`.
- Save with a schedule `AdultPrice` of `10_000_000_000m` → 400 (FluentValidation failure).
- Save, then the referenced POI is soft-deactivated, then Submit on the same draft → 400
  `PoiNotFound` at Submit (not silently passing through).

**Verify:** `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~PendingChangeFkValidation"` — new tests fail first (red, against today's code), then pass after the
fix. `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~SavePendingChange|FullyQualifiedName~SubmitPendingChange"` — no regression.

**Definition of done:** all 4 scenarios pass against a real database; existing Save/Submit unit
tests unaffected.

---

## Task 2 — Wrap Discard in a transaction (A-07)

**Files:**
- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Discard/DiscardPendingChangeCommandHandler.cs`
- New: `tests/TripMate.Api.IntegrationTests/Tours/DiscardPendingChangeConcurrencySqlServerTests.cs`

**Change:** wrap the handler's body in `dbContext.ExecuteInSerializableTransactionAsync(...)`,
matching the structure of `SubmitPendingChangeCommandHandler` exactly (same eligibility/tour/
change-set lookups, same early-return shape). No behavioral change to the success path — only
adds the transaction boundary and re-reads the change set's status inside it.

**Test scenario:** seed a Draft change set; start a Discard and a Submit concurrently against
the same change set id from two separate `DbContext`s (same pattern as the TM-110 concurrency
tests — one commits first, the other must fail cleanly, not silently delete a row the other just
changed). Assert exactly one succeeds and the other gets a clean `InvalidState`/MSG122 failure,
and the final persisted state matches whichever one actually won (never both-applied or
neither-applied).

**Verify:** `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~DiscardPendingChangeConcurrency"` — green. `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~DiscardPendingChange"` — no regression.

**Definition of done:** concurrency test green; existing Discard unit tests unaffected.

---

## Task 3 — Review against spec, full regression pass

Re-read the diff against spec.md §1-§2. Confirm: no new error codes introduced (all reuse
existing `OperatorTourErrorCodes`); no change to `CreateTourPackageCommandHandler`/
`UpdateTourDraftCommandHandler` (out of scope); A-09 genuinely needed no BE change (re-confirm by
re-reading `ListOperatorToursQueryHandler.cs:72` one more time before closing the batch).

**Final full verification:**
```
dotnet build
dotnet test tests/TripMate.Application.UnitTests
dotnet test tests/TripMate.Infrastructure.UnitTests
dotnet test tests/TripMate.Api.IntegrationTests --filter "Category=SqlServer"
dotnet format TripMate.slnx --verify-no-changes --no-restore --include $(git diff --name-only --diff-filter=ACMR origin/develop HEAD -- '*.cs')
```
All green, zero regressions, format check clean (learned from PR #266's CI failure — run this
locally before every push from now on).

---

## Finishing the branch

Per the user's updated instruction (process batches sequentially, commit as you go, open a PR
per batch for sequential merge into develop): commit after each task, run the full verification
above once at the end, then push and open the PR myself — no need to pause for confirmation
between tasks within this batch, only report the finished batch's result.
