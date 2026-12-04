# QA-P1-TM82-be-validations — spec v1

Batch 2 of the 2026-12-04 acceptance audit: the BE-only P1 findings for TM-82/TM-106 that remain
after PR #264 (A-01 fix, merged to develop as `9502eb9a`) and PR #267 (D-01 fix, merged as
`0f8761a0`). This spec covers A-02 (FK/domain validation gaps at Save/Submit), A-07 (Discard
lacking a transaction), and A-09 (Mobile/Web status-filter mismatch — BE side only). A-03, A-04,
A-05 (FE portion), A-06, A-08 (FE portion) are FE Web/Mobile findings and are explicitly out of
scope here; A-05 and A-08 each have no BE-only remainder once A-02 below is fixed (confirmed by
re-reading the handlers — see §1.4).

## 0. Sources verified this session (current code, after PR #264/#267)

- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Save/SavePendingChangeCommandHandler.cs`,
  `SavePendingChangeCommandValidator.cs` — read in full. Confirmed: no check that `CategoryId`,
  `CancellationPolicyTemplateId`, or any itinerary item's `PoiId` actually exists/is Active in the
  database. Confirmed: no upper bound on `AdultPrice`/`ChildPrice`/`InfantPrice` (unlike
  `BasePrice`, which does have `LessThanOrEqualTo(9_999_999_999.99m)`), no upper bound on
  `TotalCapacity`, `DurationDays`, `MinimumCapacity`, no range check on `MeetingLatitude`/
  `MeetingLongitude`, no duplicate-`ScheduleId` check, no duplicate-`StartAtUtc` check.
- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Submit/SubmitPendingChangeCommandHandler.cs`
  — read in full. `IsReadyForReview` checks `CancellationPolicyTemplateId > 0` (a positive-number
  check only) but never that the row exists. `CategoryId`/`PoiId` existence is never checked here
  either.
- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Approve/ApprovePendingChangeCommandHandler.cs`
  (post-#264) — read in full. Confirmed current behavior for a bad FK that survived Save/Submit:
  - A nonexistent/soft-deleted `CancellationPolicyTemplateId` is caught explicitly (line ~84-92)
    and returns a clear 409 `CancellationPolicyUnavailable`. **Already correct — not touched.**
  - A nonexistent `CategoryId` or itinerary `PoiId` is **not** checked anywhere. It survives
    `Tour.ApplyPendingChange`'s structural-only domain validation (categoryId > 0 is the only
    check; no DB access from domain code) and only fails at the final `SaveChangesAsync`
    (`ApprovePendingChangeCommandHandler.cs` line ~181-192), which PR #264 already wraps in a
    `catch (DbUpdateException)` → 503 `ServiceUnavailable`/MSG127. **This is a real improvement
    over the original 500 crash, but it is still the wrong failure mode**: a Staff member
    approving a draft with a bad `CategoryId` sees "the system is temporarily unavailable"
    (sounds like infrastructure trouble) instead of a clear, actionable 404 at the moment the
    Operator actually entered the bad value (Save/Submit).
- `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Discard/DiscardPendingChangeCommandHandler.cs`
  — read in full (§2 below).
- `src/TripMate.Application/Features/Admin/Tours/Review/PendingChangesQueue/*` and the Mobile
  tour-list filter — re-checked for A-09 (§3 below).

### 0.1 Decision on scope narrowing (A-05, A-08)

- **A-05** (audit: "Web lets editing Deposit fields on an Approved tour's pending-change, but BE
  silently ignores them") — re-read `TourPendingChangeSet.SaveDraft`/`SetProposedFields` and
  `PendingChangeScheduleItem`: **deposit fields are not part of the `TourPendingChangeSet` schema
  at all** (no `DepositXxx` column, no DTO field). There is nothing for a BE handler to silently
  drop — the BE contract simply does not expose deposit editing through this endpoint, which is
  correct per the original TM-82 spec (deposit is out of scope for pending-changes). The bug, if
  any, is entirely in `Capstone_FE` showing a form field that posts to a BE field that doesn't
  exist and getting silently ignored by JSON deserialization defaults — not a BE defect. No BE
  action here; tracked as FE-only for the next FE batch.
- **A-08** (audit: "Staff Diff View hides price/meeting-point/transportMode changes, and 409
  MSG143 gets misread as staleDecision") — re-read `GetPendingChangeDetailQuery`/
  `GetPendingChangeDetailQueryHandler`:

```
src/TripMate.Application/Features/Admin/Tours/Review/PendingChangesQueue/GetPendingChangeDetailQuery.cs
```

  needs a closer read before this spec can scope it correctly — **deferred to its own
  spec/plan** rather than folded in here, since it touches a different handler family
  (`Admin.Tours.Review`, not `Operator.Tours.PendingChanges`) and has its own FE counterpart
  (`DraftVersionReview.tsx`) that would need the same contract change reviewed together. Not
  part of this batch.

## 1. Defect A-02 — Missing FK/domain validation at Save and Submit

### 1.1 Problem

An Operator can `Save` a pending-change with:
- a `CategoryId` that doesn't exist, or exists but its category is deleted/inactive,
- an itinerary item's `PoiId` that doesn't exist, or exists but is `Inactive`,
- a schedule price (`AdultPrice`/`ChildPrice`/`InfantPrice`) beyond `DECIMAL(12,2)`'s range
  (`9_999_999_999.99`), causing a numeric overflow at the database layer,
- `TotalCapacity` or `MinimumCapacity` beyond `INT` sanity (no upper bound at all today),
- `DurationDays` with no upper bound (a day count in the millions is accepted),
- `MeetingLatitude`/`MeetingLongitude` outside valid WGS84 range,
- two schedules with the same `ScheduleId`, or two new schedules with the same `StartAtUtc`.

None of these are caught at Save or Submit. Some are later caught at Approve (now softened to a
503 instead of a 500 crash by PR #264's `catch (DbUpdateException)`), some are never caught
explicitly and simply corrupt data or cause an opaque downstream failure.

### 1.2 Fix shape

1. **`SavePendingChangeCommandValidator`**: add the missing structural bounds, mirroring
   `CreateTourPackageCommandValidator`'s existing equivalents (checked this session — read it to
   confirm the exact constants before implementing, do not duplicate a different number):
   - `AdultPrice`/`ChildPrice`/`InfantPrice` ≤ `9_999_999_999.99m` (same bound as `BasePrice`).
   - `TotalCapacity` and `MinimumCapacity` ≤ some sane upper bound — confirm the existing
     create-tour constant rather than inventing a new one.
   - `DurationDays` ≤ 365 (confirm against `CreateTourPackageCommandValidator`'s own bound if one
     exists; if none exists there either, this is a pre-existing gap shared by both handlers and
     out of scope to invent a new business rule for — flag as an open question, §1.3).
   - `MeetingLatitude`/`MeetingLongitude` within valid range when provided (reuse
     `OperatorTourValidation`'s existing coordinate check if one exists for POI creation).
   - No two schedules share a non-null `ScheduleId`; no two schedules share the same `StartAtUtc`
     (duplicate-departure guard, mirroring `OperatorTourErrorCodes.DuplicateDeparture`'s existing
     use elsewhere).
2. **`SavePendingChangeCommandHandler`**: add an explicit existence+active check for
   `request.CategoryId` (when provided) and every itinerary item's `PoiId`, inside the existing
   transaction, returning `OperatorTourErrorCodes.CategoryNotFound`/`PoiNotFound` (both already
   exist in `OperatorTourErrorCodes` — reuse, do not add new codes) — same pattern already used
   for `DestinationNotFound` a few lines below in the same handler.
3. **`SubmitPendingChangeCommandHandler`**: add the same `CategoryId`/`PoiId` existence check
   (the stored draft could have been valid at Save time but its POI/category deleted since) —
   `IsReadyForReview` only checks shape, not freshness, so this needs its own DB query, not a
   change to that pure function.
4. **`ApprovePendingChangeCommandHandler`**: no further change needed beyond what PR #264 already
   added — once Save/Submit reject a bad `CategoryId`/`PoiId` upfront, Approve should never
   encounter one in practice; PR #264's `catch (DbUpdateException)` → 503 remains as the
   defense-in-depth fallback for any other unanticipated FK violation, which is appropriate and
   is not being removed.

### 1.3 Confirmed bounds (checked against `CreateTourPackageCommandValidator` this session — no
open question remains)

- `DurationDays`: `InclusiveBetween(1, 365)` — existing constant in
  `CreateTourPackageCommandValidator.cs:18`, mirror exactly.
- `TotalCapacity`: `InclusiveBetween(1, 10_000)` — `CreateTourPackageCommandValidator.cs:72`,
  mirror exactly. `MinimumCapacity` already has `GreaterThan(0).LessThanOrEqualTo(TotalCapacity)`
  in `SavePendingChangeCommandValidator` — no change needed there.
- `MeetingLatitude`/`MeetingLongitude`: `InclusiveBetween(-90m, 90m)` /
  `InclusiveBetween(-180m, 180m)` — reuse `ExplorePoisQuery.MinLatitude/MaxLatitude/MinLongitude/
  MaxLongitude` constants (`src/TripMate.Application/Features/PointsOfInterest/Explore/ExplorePoisQuery.cs:19-22`),
  the same ones `SearchSelectablePoisQueryValidator` already uses, rather than inlining magic
  numbers (AGENTS.md §4.1).
- `AdultPrice`/`ChildPrice`/`InfantPrice` upper bound: `9_999_999_999.99m`, same constant already
  used for `BasePrice` in this same validator (line 21) — mirror onto the three schedule price
  fields.

## 2. Defect A-07 — `DiscardPendingChangeCommandHandler` has no transaction

### 2.1 Problem — confirmed by reading `DiscardPendingChangeCommandHandler.cs` in full this session

Confirmed: the entire handler body (eligibility check, tour lookup, change-set lookup, status
check, `Remove`, `SaveChangesAsync`) runs with **no** `ExecuteInSerializableTransactionAsync`
wrapper, unlike `SavePendingChangeCommandHandler`/`SubmitPendingChangeCommandHandler`/
`ApprovePendingChangeCommandHandler`, all three of which do use it. Concrete race: Discard reads
`changeSet.Status == Draft` (not yet inside any transaction isolation), a concurrent Submit
commits `Draft -> PendingReview` in its own serializable transaction, and Discard — still holding
its stale in-memory `changeSet` object — proceeds to `Remove` + `SaveChangesAsync` anyway,
deleting a change set the operator had, by that point, already submitted for Staff review.

### 2.2 Fix shape — confirmed and verified empirically

Wrapped the handler's existing delete in `ExecuteInSerializableTransactionAsync`, matching the
sibling handlers' structure exactly (re-checks the change set's status inside the transaction
immediately before deleting). Verified this session with a barriered concurrency test (a
`SaveChangesAsync` interceptor forcing both Discard's and Submit's transactions to genuinely
contend for the same row, rather than relying on request ordering, which passes trivially either
way and proves nothing): against the original code, both requests reported success in 5/5 runs
(Discard's unconditional `DELETE ... WHERE Id = @id` never checked whether Submit had changed the
row's `Status`); with the fix, exactly one request won in 5/5 runs, never both. The correct
outcome is **mutual exclusion** — either side may legitimately win the race — not "Submit always
wins"; the defect this fix closes is specifically *both* reporting success.

## 3. Defect A-09 — Published vs. Approved status filter mismatch (BE + Mobile)

### 3.1 Problem — confirmed, but the conclusion is different from the original audit

Confirmed by reading `Tour.Approve`/`Tour.Publish` (`Tour.cs:421-454`) and
`ApproveTourCommandHandler` (`TourReviewCommandHandlers.cs:52`) this session:
`ApproveTourCommandHandler` calls `tour.Approve(reviewerId, now, publishedAtUtc: now)` — every
tour approved through UC-59 ends up `Status == Approved` **with `PublishedAtUtc` already set**,
and goes live for booking immediately. `Tour.Publish()` (a distinct method that sets
`Status = Published`) is never called from this path. So `Status == Published` and
`Status == Approved` are **not** "not yet live" vs. "live" — both can be live; `PublishedAtUtc`
is the actual live/not-live signal, `Status` is a separate review-workflow state. A client
filtering strictly on `Status == Published` will indeed miss every tour approved through the
normal UC-59 flow, since none of them ever reach that status today.

This is a real client-side defect (filtering on the wrong field), but **`ListOperatorToursQueryHandler`
already exposes the correct field**: `OperatorTourListItemDto.PublishedAtUtc`
(`ListOperatorToursQueryHandler.cs:72`) is already populated from `tour.PublishedAtUtc` on every
response, regardless of which status filter was requested. There is no missing data on the BE
side — a client needs to filter/display based on `PublishedAtUtc.HasValue`, not `Status`.

### 3.2 Fix shape — no BE change

No BE action for A-09. The data a correct client needs is already in the existing contract. Any
fix is entirely in `Capstone_Mobile`'s filter logic (use `publishedAtUtc != null` for "live",
`status` only for the review-workflow state) and is deferred to the Mobile batch, not this one —
this session's `Capstone_Mobile` checkout did not contain the files the original audit named
(`operator_tours_page.dart` and similar), so the exact client-side fix needs that repo's own
session to locate and change the real file.

## 4. Acceptance criteria

1. Saving a pending-change with a nonexistent `CategoryId` fails with
   `OperatorTourErrorCodes.CategoryNotFound` (404), not a later 503 at Approve.
2. Saving a pending-change with a nonexistent or Inactive itinerary `PoiId` fails with
   `OperatorTourErrorCodes.PoiNotFound` (404).
3. Saving a pending-change with a schedule price beyond `9_999_999_999.99` fails validation (400)
   instead of causing a numeric-overflow failure downstream.
4. Submitting a pending-change whose stored `CategoryId`/itinerary `PoiId` became invalid after
   Save (deleted/deactivated in between) fails at Submit with the same error codes as #1/#2, not
   silently passing through to Approve.
5. A new SQL Server integration test (or equivalent) covers 1-4 against a real database.
6. `DiscardPendingChangeCommandHandler` runs inside `ExecuteInSerializableTransactionAsync`,
   re-checking the change set's status immediately before deleting; a concurrent Submit racing a
   Discard results in exactly one winner and a clean `InvalidState`/MSG122 failure for the loser —
   never both reporting success, never a silent delete of an already-submitted change set.
7. `dotnet test` stays green; no regression in existing
   `SavePendingChangeCommandHandlerTests`/`SubmitPendingChangeCommandHandlerTests`/
   `DiscardPendingChangeCommandHandlerTests`.

## 5. Out of scope

- A-03, A-04, A-06: `Capstone_FE` only — not touched in this spec.
- A-05: confirmed no BE remainder (§0.1) — FE-only, deferred.
- A-08: deferred to its own spec (§0.1) — touches a different handler family and has an FE
  counterpart that needs reviewing together, not split across batches.
- Any change to `CreateTourPackageCommandHandler`/`UpdateTourDraftCommandHandler` (the direct
  Draft/Rejected edit path) — this batch only touches the `PendingChanges` (draft-version) family.
