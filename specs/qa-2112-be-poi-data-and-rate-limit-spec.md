# QA 2026-12-21, BE PR 1: POI search aliases, four places set Inactive, and the 422 that costs a rate-limit slot

Status: APPROVED by the owner on 2026-12-22, with the answers in section 8 (Q4 changed to yes). Nothing is built; the plan is `plans/qa-2112-be-poi-data-and-rate-limit-plan.md`.
Source: `D:\HoangTrinh05\tripmate-plan-qa-master-2026-12-21.md` (QA-08, QA-02, QA-05). Base: `origin/develop` f240bd5b.
Branch: `fix/qa-2112-be-backlog` (worktree `_wt/Capstone_BE_qa2112`).

## 1. Scope

In scope (three independent parts of one PR):

- **A. QA-08, search aliases.** Make "Bảo tàng Chăm" and "Sân bay Quốc tế Đà Nẵng" (and close spellings) find the right place, first.
- **B. QA-02, four places set Inactive.** `Sông Hàn`, `Hòn Sụp`, `CHỢ NAM Ô`, `Lăng Mộ Ngài Nguyễn Văn Diêu` stop being planned.
- **C. QA-05 (first branch), a 422 must not cost a rate-limit slot.** A request that fails because the constraints cannot be met must not trigger the generate cooldown or use quota.

Out of scope (recorded, not built here):

- `Đài Vọng Giang` is kept as is; it waits for `parentPoiId` (group D, QA-03).
- QA-05 "Địa điểm #7, Địa điểm #4882" (section 7): needs a BE and an FE change; proposed as a small follow-up PR.
- The Chợ Đêm "next day 08:00" button: done on the FE (PR #359).
- QA-01, QA-04, QA-18 (solver rules), QA-03 (parent places), QA-14 (avatars), QA-24.

## 2. What the code and the Azure data show

All Azure checks were read-only SELECTs on `tripmate-sql-capstone48` / `TripMateDB` (2026-12-22).

### 2.1 Search (A)

- The picker calls `GET /pois/selectable` (`SearchSelectablePoisQueryHandler`). A place is returned only if it is `Active`, has opening hours, a `source_url` and a `verified_at`.
- Ranking already puts first (rank 0) a place whose name, or one of its `search_aliases` (separated by `|`, compared without spaces, dashes or accents), equals the query. Names that merely contain the query are rank 1, and so on. So an alias that equals the typed text is enough to reach #1: **no ranking code change is needed.** (Owner's question 2: answered by reading the ranking; it will also be proved by a test, section 5.)
- Today: only 3 places have aliases (migration `20261220_poi_search_aliases.sql`: Bà Nà, Ngũ Hành Sơn, VinWonders).
- Findings on the places named in the ticket:

| Query | Place (poi_id) | Status | Problem |
|---|---|---|---|
| Bảo tàng Chăm | `Bảo tàng Điêu khắc Chăm Đà Nẵng` (1) | Active, verified | Name does not contain "Bảo tàng Chăm". A duplicate (4482) is Inactive. Alias is enough. |
| Sân bay Quốc tế Đà Nẵng | `Cảng hàng không quốc tế Đà Nẵng` (5088) | Active, 7 opening-hour rows (00:00 to 23:59) | **`verified_at` is NULL**, so the selectable search never returns it, for any query. Alias alone does nothing. 217 Active places have no `verified_at`. |
| Công viên Châu Á | `Công viên Châu Á - Asia Park` (342) | **Inactive** (changed 2026-12-10 00:01 UTC) | It returns 0 results because it is Inactive, not because the alias is missing. Reason not found in the repo. |

- Other places with "sân bay" in the name (`King sân bay` 4196, `Sân Bay Quán` 4555, `Việt+ Sân Bay` 3669) are food places. An exact alias on 5088 ranks above them.

### 2.2 Inactive places (B)

Checked on Azure: `Sông Hàn` (2956), `Hòn Sụp` (3436), `CHỢ NAM Ô` (5503), `Lăng Mộ Ngài Nguyễn Văn Diêu` (2691) are all Active with hours and verified. None is in an Active itinerary that has not ended, a favourite, a review or a tour stop. They appear in 13, 12, 1 and 10 itinerary items (history only). `Cầu Sông Hàn` (4078), `Đường đi bộ bờ sông Hàn` (3431), `Tàu Rồng Sông Hàn` (5578) and other places with similar names are NOT touched.

Effect of `Inactive` (as documented in the earlier seed `20261216_seed_poi_non_tourism_inactive.sql`): the place disappears from Explore, search, the planner, favourites, tours and routes; an itinerary that already holds it still opens and shows the stop as unavailable.

### 2.3 Rate limit (C)

- `CreateSchedulingRequestCommandHandler` takes a slot from `IGenerateRateLimiter.TryAcquireAsync` after the request is reserved and before the plan is solved. When the plan is infeasible it calls `request.FailGeneration(...)` and returns the 422 (`planning.constraints_infeasible`), but the slot is never given back.
- The limiter has two rules (defaults: cooldown 15 s, 3 fresh generations per minute): the cooldown runs from the latest accepted request. So a 422 followed at once by the "raise the budget and create again" button returns 429 (`Vui lòng chờ ... giây`). This is what the QA saw.
- There is no way to give a slot back: the interface has only `TryAcquireAsync`, with an in-memory and a Redis (Lua script) implementation.
- Replays of an already failed request do not take a slot (the slot is taken only for a new reservation), so they are not affected.
- A timeout, a routing failure or an unexpected error also keep their slot today. This PR leaves those as they are (they are server faults, not the traveler's input).

## 3. Decisions of the owner already given

1. The four places in B are exactly the list in section 2.2; `Đài Vọng Giang` stays.
2. For A, check whether ranking already puts the airport first (done, section 2.1).
3. The "next day 08:00" button is not a BE matter.
4. The names of unplaced places: record it, split a small BE+FE PR later or include it if neat (see section 7).

## 4. Design

### 4.1 A and B: one idempotent data migration each

Following the precedent `20261220_poi_search_aliases.sql` (under `database/migrations/`, applied through the `db-migrate.yml` workflow, matched on id AND name so a database without these places is untouched, a value already set is kept).

- `20261222_poi_search_aliases_qa2112.sql`, aliases (values separated by `|`):
  - poi 1 `Bảo tàng Điêu khắc Chăm Đà Nẵng`: `Bảo tàng Chăm|Bảo tàng Điêu khắc Chăm|Cham Museum|Museum of Cham Sculpture`
  - poi 5088 `Cảng hàng không quốc tế Đà Nẵng`: `Sân bay Quốc tế Đà Nẵng|Sân bay Đà Nẵng|Sân bay DAD|Da Nang International Airport|Danang Airport`; the same migration also sets `verified_at` for this place only (Q1), because without it the place is never returned.
  - poi 342 is left alone (Q2).
  - Aliases are only set when `search_aliases IS NULL`, and `verified_at` only when it is NULL, as in the precedent.
- `20261222_poi_inactive_qa2112.sql`, status: sets `status = 'Inactive'` and `updated_at` for the four places when they are matched by id and name (accent-insensitive) and are still `Active`. A place is skipped, and listed with the reason, if it is in an Active itinerary that has not ended, a favourite, a review or a tour stop. (Same safety as the 2026-12-16 seed, written as a plain migration so it goes through the one workflow.) Prints a ready undo statement.
- Both are idempotent and safe to run on databases that do not have these rows.
- Because both files are directly under `database/migrations/`, the PR needs the label `migration-coordinated` (gate TM-250), and the migration must be run right after the merge (`develop` auto-deploys; the workflow only runs from `develop`).

### 4.2 C: give the slot back

- `GenerateRateLimitDecision` gets a `PermitToken` (an opaque string) when `Allowed` is true.
- `IGenerateRateLimiter` gets `ReleaseAsync(long userId, string permitToken, CancellationToken)`:
  - in-memory: remove that accepted timestamp from the user's queue and set the cooldown reference to the newest remaining accepted timestamp (or none);
  - Redis: `ZREM` of that member from the user's sorted set (the member is already unique: `nowMs:uniqueToken`); the cooldown and the quota are both computed from this set, so removing it restores both.
- `CreateSchedulingRequestCommandHandler` keeps the token and calls `ReleaseAsync` only when the final result is a constraint failure (`prepared.Plan is null` with a failure code other than timeout, i.e. the `FailGeneration` branch that returns 422). Success, timeout, routing and unexpected failures: unchanged.
- A failure to release (Redis down, cancellation) is logged and never changes the response the traveler gets.
- `CreateTripCommandHandler` (multi-day trips, `POST /trips`) uses the same limiter and the same 422 shortcuts on the FE banner (FE PR #366), so it gets the same release (owner's answer Q4 = yes):
  - `CheckRateLimitAsync` today returns only the refusal (or null). It will also give back the permit token of an accepted request.
  - The slot is released when planning fails with `ConstraintsInfeasible` or `LodgingUnavailable` (the two codes that `EndFailedPlanningAsync` treats as a final answer, answered 422). A timeout, a lost lease, a routing failure, a save failure or an unexpected error keep their slot, as today.
  - A refused request (429) holds no slot, so there is nothing to release.

## 5. Acceptance criteria and tests (red first, then green)

A. Search
1. With the alias on place 1, searching "Bảo tàng Chăm" returns it first; "bao tang cham" too (accent-insensitive).
2. With the alias on 5088 and a verified place, "Sân bay Quốc tế Đà Nẵng" returns it before a place that only contains "sân bay" in the name (test in `SearchSelectablePoisSqlServerTests`, extending the existing alias test).
3. The alias migration sets the values only on a row matched by id and name, leaves a value already set, and runs twice with the same result.

B. Inactive
4. The migration changes exactly the four places when they have no dependency; reports and skips a place that has one; running it again changes nothing; places with similar names are untouched.

C. Rate limit
5. In-memory limiter: acquire, release, acquire again at once succeeds (cooldown gone); a release of an unknown token does nothing; the quota counts only kept slots.
6. Redis limiter (integration test, skipped without Redis, as the existing ones): same behaviour.
7. Scheduling handler: an infeasible request releases its slot; a successful one, a timeout and a routing failure do not; a release that throws does not change the 422.
8. Trip handler: a plan that fails with `ConstraintsInfeasible` or `LodgingUnavailable` releases its slot; a success, a timeout and a routing failure do not; a release that throws does not change the 422.
9. A 422 followed at once by a new request (scheduling and trip) is not answered 429 (handler-level test with the real in-memory limiter, not an HTTP test).

How it will be checked for real: unit tests and the SQL Server integration tests locally; after the migration runs on Azure, read-only SELECTs of the aliases and statuses and an API search ("Bảo tàng Chăm", "Sân bay Quốc tế Đà Nẵng") as a UAT traveler, then clean up (the repo notes on UAT cleanup apply).

## 6. Risks

- Giving back the slot of a 422 lets a traveler send more failing requests than 3 per minute, and each runs the solver. Mitigation: the existing reservation/idempotency and the preview endpoint remain; if it becomes a problem, a separate smaller "failed attempts" quota can be added (not now).
- Setting `verified_at` on 5088 states that someone checked its source and hours. The record has a Google Maps source and 24-hour hours; the owner must confirm it (Q1).
- The Inactive migration changes search and planning results at once on production once it runs.
- Redis path cannot be exercised locally without Redis; covered by the existing Redis test class when Redis is available.

## 7. Recorded for a follow-up (not in this PR): names for unplaced places

`ItineraryOverflowDto` returns `UnplacedPoiIds` only (ids). Those places are not in `itinerary.items`, so the FE cannot look up a name and falls back to "Địa điểm #7". Proposal: add an additive `UnplacedPois` list (`poiId`, `name`) next to `UnplacedPoiIds` in `ItineraryOverflowDto.From` (one extra query for the names), then let the FE use it. It is small, but it changes a public response and the FE page, so it is better as its own small BE+FE pair of PRs after this one.

## 8. Questions for the owner and his answers (2026-12-22)

- **Q1.** Set `verified_at` on the airport place 5088 so that it can be found and chosen? **Yes, only this place** (the other 216 Active unverified places are not touched). The migration sets it to the time it runs, only when it is still NULL and the id and name match.
- **Q2.** `Công viên Châu Á - Asia Park` (342), Inactive since 2026-12-10: **leave it Inactive, no alias.** The QA result "0 results" is then the intended result and is reported back to the QA team.
- **Q3.** Give back the whole slot (cooldown and quota) when the answer is 422? **Yes.**
- **Q4.** Apply the same release to `CreateTripCommandHandler`? **Yes** (changed from the proposed default), so that the FE shortcuts of PR #366 do not hit a 429 after a 422 on multi-day trips either.
- **Q5.** Unplaced-place names as a separate BE+FE follow-up? **Yes, separate.**
