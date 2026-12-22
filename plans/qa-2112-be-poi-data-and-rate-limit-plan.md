# Plan: QA 2026-12-21, BE PR 1 (POI aliases, four places Inactive, 422 gives its rate-limit slot back)

Spec (approved 2026-12-22): `specs/qa-2112-be-poi-data-and-rate-limit-spec.md`.
Status: DRAFT, waiting for the owner's approval. Nothing is built.
Branch / worktree: `fix/qa-2112-be-backlog`, `_wt/Capstone_BE_qa2112`.

Rules for every task: test first and watched red (for the right reason), then the least code, then refactor; one task at a time; review between tasks (Critical blocks the next task); no commit, push or PR unless the owner asks; no `.env`, no secrets in files; `.cs` files end without a final newline (BE CI format rule); no EF migrations (SQL scripts only).

Test commands used below (from the worktree root):

- Unit: `dotnet test tests/TripMate.Application.UnitTests --filter "<name>"` and `dotnet test tests/TripMate.Infrastructure.UnitTests --filter "<name>"`.
- SQL Server integration: `TRIPMATE_SQLSERVER_TEST_CONNECTION` against the local docker SQL Server (never Azure, per the repo rule for these tests) and `--filter "Category=SqlServer"`.
- Redis integration: needs a local Redis (`[RedisFact]` skips without it).
- Before the end: `dotnet format --verify-no-changes` (as CI) and `dotnet test TripMate.slnx -c Release --filter "Category!=SqlServer&Category!=Redis"`.

## Task list

### T0. Baseline
- Do: build the solution and run the two unit-test projects on the clean worktree. Check the local docker SQL Server and Redis are reachable (if not, say which tests could not run).
- Verify: `dotnet build TripMate.slnx -c Release` and `dotnet test TripMate.slnx -c Release --filter "Category!=SqlServer&Category!=Redis"`.
- Done when: green, or every failure that already exists is named and shown to be on `develop` too. No code change.

### T1. Limiter contract + in-memory release (spec 4.2, criterion 5)
- Files: `src/TripMate.Application/Common/Interfaces/IGenerateRateLimiter.cs`, `src/TripMate.Infrastructure/Services/InMemoryGenerateRateLimiter.cs`, test `tests/TripMate.Infrastructure.UnitTests/Services/InMemoryGenerateRateLimiterTests.cs`.
- Red first: acquire, release the permit, acquire again at once is allowed; release then the quota counts only the kept slots; releasing an unknown or already released token does nothing; release only the newest slot makes the previous accepted time the cooldown reference; a released slot of another user is not touched.
- Code: `GenerateRateLimitDecision` gets `string? PermitToken = null` (set when allowed). `IGenerateRateLimiter` gets `ValueTask ReleaseAsync(long userId, string permitToken, CancellationToken)` as a default interface method that does nothing, so the seven test fakes (`AllowAll...`, `FixedDecision...`, `Rejecting...`, `CountingAllowing...`, `CountingLimiter`) keep compiling without edits. The in-memory limiter keeps the token with each timestamp and removes it on release.
- Verify: `dotnet test tests/TripMate.Infrastructure.UnitTests --filter "InMemoryGenerateRateLimiter"`.
- Done when: new tests were red, then green; existing limiter tests still green.

### T2. Redis release (criterion 6)
- Files: `src/TripMate.Infrastructure/Services/Redis/RedisRateLimitLuaScript.cs`, `.../RedisGenerateRateLimiter.cs`, tests `tests/TripMate.Infrastructure.UnitTests/Services/RedisGenerateRateLimiterTests.cs` and `tests/TripMate.Api.IntegrationTests/Scheduling/GenerateRateLimiterRedisTests.cs`.
- Red first: unit test with the existing evaluator hook style (a hook for the remove call): an allowed decision carries a token; `ReleaseAsync` removes exactly that member from the user's key and writes a log (not an exception) when the store fails; integration (`[RedisFact]`): acquire, release, acquire at once is allowed, and the quota afterwards counts only kept slots.
- Code: the Lua member becomes the unique token itself (the score stays the time), so the token is enough to remove it (`ZREM`); `PermitToken` = that token. Members already in Redis in the old `time:token` form expire within the key TTL; check no existing test asserts the old member format before changing it.
- Verify: unit filter `RedisGenerateRateLimiter`; with Redis: `dotnet test tests/TripMate.Api.IntegrationTests --filter "GenerateRateLimiterRedis"`.
- Done when: green; if no local Redis, the integration test is reported as NOT run and the unit test covers the logic.

### T3. Scheduling handler gives the slot back (criteria 7, 9)
- Files: `src/TripMate.Application/Features/Scheduling/Create/CreateSchedulingRequestCommandHandler.cs`, test `tests/TripMate.Application.UnitTests/Features/Scheduling/Create/CreateSchedulingRequestCommandHandlerTests.cs`.
- Red first: with a recording limiter: infeasible (422 path) releases once with the permit it was given; a success, a timeout, a routing failure and an unexpected error do not release; a limiter whose release throws still returns the same 422; a replay of a failed request neither acquires nor releases; with the real in-memory limiter a 422 followed at once by a new request is not answered 429.
- Code: keep the permit token of the allowed decision; call a small private `ReleasePermitAsync` (catches and logs everything, never throws) in the `prepared.Plan is null` branch that ends in `FailGeneration` for a constraint failure (not for the timeout branch).
- Verify: `dotnet test tests/TripMate.Application.UnitTests --filter "CreateSchedulingRequestCommandHandler"`.
- Done when: new tests red then green; the rest of the handler tests unchanged and green.

### T4. Trip handler gives the slot back (criteria 8, 9)
- Files: `src/TripMate.Application/Features/Trips/Create/CreateTripCommandHandler.cs`, test `tests/TripMate.Application.UnitTests/Features/Trips/CreateTripCommandHandlerTests.cs` (it already has `CountingLimiter`; extend it to record releases).
- Red first: `ConstraintsInfeasible` and `LodgingUnavailable` release once; a success, a timeout / lost lease, a routing failure and a save failure do not; a release that throws still returns the same failure; 422 then an immediate new request is not answered 429 with the real in-memory limiter.
- Code: `CheckRateLimitAsync` returns the permit token with the allowed outcome (for example a small result type instead of `Result?`); `EndFailedPlanningAsync` (or its caller) releases only for the two final codes, with the same never-throw helper (share it with T3 only if it is already identical; otherwise keep two small private methods).
- Verify: `dotnet test tests/TripMate.Application.UnitTests --filter "CreateTripCommandHandler"`.
- Done when: green, and `CreateTripCommandHandler` behaviour for a refused request (429) is unchanged.

### T5. Alias and verified migration + search ranking test (criteria 1 to 3)
- Files: NEW `database/migrations/20261222_poi_search_aliases_qa2112.sql`, test `tests/TripMate.Api.IntegrationTests/PointsOfInterest/SearchSelectablePoisSqlServerTests.cs` (extend the existing alias test) and a new migration test in the style of `UserUnlockMigrationSqlServerTests.cs`.
- Red first: (a) with the alias on a verified place named like poi 1, "Bảo tàng Chăm" and "bao tang cham" return it first; (b) with the alias on a place named like poi 5088 that is verified, "Sân bay Quốc tế Đà Nẵng" returns it before a place that only has "sân bay" in the name; (c) the migration run twice: sets the aliases only where `search_aliases IS NULL` and id and name match, sets `verified_at` only on place 5088 when NULL and name matches, leaves any other row (including another unverified place and poi 342) unchanged, and does nothing on a database without these rows.
- Code: the migration, same style and guards as `20261220_poi_search_aliases.sql` (dynamic SQL for the column, `SET QUOTED_IDENTIFIER ON`, one transaction, idempotent).
- Verify: `dotnet test tests/TripMate.Api.IntegrationTests --filter "SearchSelectablePois|PoiSearchAliasesQa2112"` against the local docker SQL Server.
- Done when: red then green; the migration is read again line by line against the spec (aliases list, only poi 1 and 5088, 342 untouched).

### T6. Inactive migration (criterion 4)
- Files: NEW `database/migrations/20261222_poi_inactive_qa2112.sql`, a migration test (same style as T5).
- Red first: on a throwaway database with the four places (ids 2956, 3436, 5503, 2691 and the exact names) the migration sets `Inactive`; a place in an Active itinerary that has not ended, with a favourite, a review or a tour stop is skipped and reported; a place with a similar name (for example `Cầu Sông Hàn`) and a place with the right id but another name are untouched; second run changes nothing; a database without these rows is untouched.
- Code: the migration with the dependency checks of `database/seeds/20261216_seed_poi_non_tourism_inactive.sql` (same queries), `updated_at` set, printed undo statement. It does not use the `@DryRun` switch of the seed, because it runs through the workflow; the single transaction and idempotency are the safety.
- Verify: `dotnet test tests/TripMate.Api.IntegrationTests --filter "PoiInactiveQa2112"`.
- Done when: red then green; also read the file against the precedent for any dependency query it forgot.

### T7. Whole-PR verification and review
- Run: `dotnet build TripMate.slnx -c Release`, `dotnet format --verify-no-changes`, `dotnet test TripMate.slnx -c Release --filter "Category!=SqlServer&Category!=Redis"`, then the SQL Server tests of T5 and T6 and the Redis tests of T2 (say if Redis or docker was not available). Check the benchmark rule: this PR does not edit Scheduling `Common/Csp/Routing` solver code, so no benchmark regeneration is expected; confirm by `git diff --stat`.
- Review the diff against the spec (scope, nothing extra), list Critical and Minor findings, fix Critical.
- Done when: all green, diff reviewed, report names anything not run.

### T8. Finish (owner decides)
- Do not merge, push or open a PR on my own. Ask the owner: open a PR (label `migration-coordinated` is needed because two files are directly under `database/migrations/`), keep the branch, merge or discard.
- If the owner opens the PR: the migrations run on Azure through `db-migrate.yml` right after the merge to `develop` (it auto-deploys, the workflow only runs from `develop`); then read-only SELECTs on Azure of the aliases, `verified_at` of 5088 and the four statuses; then an API check as a UAT traveler ("Bảo tàng Chăm", "Sân bay Quốc tế Đà Nẵng", the four places gone) and clean up the test data. Tell the QA team that "Công viên Châu Á" returning 0 is intended.

## Order and dependencies

T0 first. T1 then T2 (T2 uses the contract of T1). T3 and T4 need T1 (and use the in-memory limiter of T1 for the "not answered 429" tests); T2 is not needed by them. T5 and T6 are independent of T1 to T4 and of each other, and are run after T4 so the code-only part is finished first. T7 and T8 last.

## Risks and how the plan handles them

- Adding a method to a widely faked interface: solved with a default interface method, so no fake needs an edit; the two real limiters implement it.
- The Redis path cannot be proved without Redis: unit test with the hook plus the `[RedisFact]` test, and the report says which ran.
- Production data migrations: guarded by id and name, idempotent, skipping places with dependencies; verified on a throwaway local database, then read-only on Azure after the workflow; nothing is applied to Azure by hand.
- Giving slots back removes a brake on repeated failing requests: accepted by the owner (Q3); the reservation and idempotency stay.
