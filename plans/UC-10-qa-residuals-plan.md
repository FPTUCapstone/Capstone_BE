# UC-10 `/plan` QA residuals — implementation plan (DRAFT, awaiting approval)

Spec: `specs/UC-10-qa-residuals-spec.md` (approved 2026-12-19: D1 yes, D2 A, D3 A, D4 A).
Base: `origin/develop` (re-fetch before step 1; spec was written on `2817f6e9`). No code is changed until this plan is approved.

## Facts checked while planning

- No Web or Mobile code is keyed on the English message text (grep of every sentence in spec section 3 in `Capstone_FE/src` and `Capstone_Mobile/lib`: 0 hits). Clients map on `errorCode`, so the translations are safe.
- Only 6 test files assert an English sentence today: `ItineraryGenerationServiceTests`, `ItineraryGenerationServiceSuggestedRestTests`, `CreateSchedulingRequestCommandHandlerTests`, `CreateSchedulingRequestEndpointTests` (integration), plus the two noted in step 3. The other sentences have no test yet, so each gets a new test first.
- Property name for the itinerary start is `ValidFromUtc` (`Itinerary.cs`). `ListMyItinerariesQuery` items already carry `ValidFrom`.
- Line numbers have drifted since the spec: in `SupportChatLiveDataReader.cs` the two action labels are at ~380-381 and the payload `item.Title` at ~395 (confirmed by search, not by line).
- The share snapshot stores the title (`ItineraryShare.Title`) and `GetShare` returns `snapshot.Title` (`ItineraryShareHandlers.cs:152`), so shares already saved keep `Generated itinerary - …` unless it is also fixed on read.

## Design decisions (proposed, please confirm or correct)

1. **One home for the new texts:** `internal static class SchedulingMessages` in `Features/Scheduling/Common/`, used by Scheduling, Trips and Itineraries. Tests assert the behaviour (the message a failing request returns), not the constant, wherever the path is reachable.
2. **Helper (D2):** `ItineraryTitle.ForDisplay(string? title, DateTimeOffset? startAt)` in `Features/Itineraries/Common/ItineraryTitle.cs`.
   - Sentinel = same pattern the clients use: `^Generated itinerary(?:\s*-\s*.+)?$`, case-insensitive, on the trimmed title.
   - Sentinel + `startAt` → `Lịch trình dd/MM/yyyy`, date taken in `Asia/Ho_Chi_Minh` (the UTC date and the local date can differ for an early start, and the sentinel itself is written from both).
   - Sentinel without `startAt` → `Lịch trình`.
   - Any other title → trimmed, unchanged. `null`/blank → `null`, so the existing `?? "…"` fallbacks keep working.
3. **Where the helper is NOT used:** `ListMyItineraries` and `GetItineraryDetail` keep returning the raw stored title. Web and Mobile replace it with the stop-based title ("Cầu Rồng – Chùa Linh Ứng"); wrapping it there would lose that. A regression test pins this.
4. **Not in scope (observed, not planned):** English fallbacks `Shared itinerary` (`ItineraryShare.DefaultTitle`) and `Rest stop` (share item name) in the share path. They are outside the approved spec; say the word and they become a step in R2.

## Steps

All work on a new local branch `fix/plan-qa-residuals` from fresh `origin/develop` in worktree `_wt/Capstone_BE_qa`; the spec and this plan are the first commit. Nothing is pushed without your say-so. Each step is red → green → refactor, one at a time, with a review between steps.

0. **Baseline.** `git fetch`, create the branch, `dotnet build`, run the touched test groups (Scheduling, Trips, Itineraries, SupportChat, ItineraryShare) in separate runs (the Golden and allocation tests flake when run together on this machine, but pass alone). Record the numbers.
1. **R1-a `ItineraryGenerationService`** (8 texts: lines ~102, 108, 117, 181, 327, 333, 339, 344, 378). Failing tests first for each reachable path (invalid request, unavailable mandatory place, unknown cost with a budget, no distinct visit, unavailable selected visit, mandatory removal, order cannot fit, solver timeout); update the existing assertions in `ItineraryGenerationServiceTests` and `ItineraryGenerationServiceSuggestedRestTests`. Then add `SchedulingMessages` and use it.
2. **R1-b `TripPlanner`** (budget, no selectable location, no places for day, no place can be visited: lines ~137, 154, 240, 273) and the trip 429 (`CreateTripCommandHandler.cs:371`). Tests in `TripPlannerTests` and `CreateTripCommandHandlerTests`.
3. **R1-c Create handler:** `RoutingUnavailableMessage` (line 59), 429 (line 179) and the three "cannot produce an itinerary" fallbacks (`CreateSchedulingRequestCommandHandler.cs` ~679, ~1231 and `TripPlanner.cs` ~267). Update `CreateSchedulingRequestCommandHandlerTests` and the integration test `CreateSchedulingRequestEndpointTests`. Fallbacks that cannot be reached through the handler get a direct test on the constant.
4. **R1-d `ItineraryVersionService`** `no_alternative` (line ~204). Test in `ItineraryVersionServiceTests`; `errorCode` `itinerary.no_alternative` and HTTP 422 asserted unchanged.
5. **R2-a helper.** `ItineraryTitleTests`: sentinel with date, without date, different case, extra spaces, custom title unchanged, null/blank → null, 200-char title unchanged, 2026-12-19T18:00Z → `20/12/2026`. Then `ItineraryTitle`.
6. **R2-b call sites.**
   - `SupportChatLiveDataReader`: both action labels and `items[].Title` in the payload (it feeds the chat answer), using `item.ValidFrom`.
   - `ItineraryShareHandlers`: write path (add `ValidFromUtc` to the header projection; store `ForDisplay(...) ?? DefaultTitle`) and read path (`GetShare`: for snapshots saved before the fix, use the earliest item arrival as `startAt`).
   - Tests: `SupportChatLiveDataReaderTests`; a case in `ItinerarySharesAndLeaveSqlServerTests` for write and read; a regression test that list/detail still return the raw title.
7. **Verification.** `dotnet build`; the groups from step 0 again (separately); `dotnet format --verify-no-changes` is not meaningful on Windows (CRLF), CI runs it on Linux. Integration/SQL tests run locally if the SQL container is up, otherwise CI is the check. Report real numbers, including anything skipped.
8. **Finish.** Ask: merge / PR / keep / discard. Merge to `develop` deploys BE automatically (no migration, no config).
9. **After deploy (needs the UAT password again from you):** repeat the production checks from spec section 8 as `tr28` (Vietnamese 422, Vietnamese 429, Vietnamese `no_alternative`, a shared itinerary and a support-chat action without `Generated itinerary`), then delete the test rows again and tell you what was removed.

## Risks

- A translation that is too long for a UI toast. Mitigation: all texts are one sentence; the Web/Mobile dialogs already show `errorCode`-mapped copy first.
- Shared snapshots saved before the fix: handled on read (step 6), not by editing data.
- The helper hides a user's real title only if it is exactly the sentinel; a user-typed title is never changed (tested).
- Flaky local Golden/allocation tests: run in separate invocations; treat a failure that passes alone as the known local flake, and say so.

## Out of scope

BUG-01 policy, BUG-15, BUG-03, BUG-21, rate-limiter behaviour, airport/alias data, FluentValidation texts, Web/Mobile changes, schema or config changes.
