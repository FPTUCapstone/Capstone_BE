# UC-10 `/plan` QA residuals — spec (DRAFT, awaiting approval)

Date: 2026-12-19. Base: `develop` @ `2817f6e9` (BE #362, Web #342, Mobile #191 merged 2026-12-18).
Source: `TripMate_QA_Report_Plan_Itinerary` (22 findings) and `BAN-GIAO-2026-12-18.md`.

## 1. Where we are (verified on production 2026-12-19)

Re-tested on `tripmate.com.vn` through the API as `tr28` (BE `2817f6e9`, deployment `success`). Test data was removed afterwards.

| Finding | Result |
|---|---|
| BUG-02 buffer | Pass: 0 min at 0 m, 5 min under 1 km, 15 min (SystemConfig) from 1 km |
| BUG-11 rest after last stop | Pass: a rest is only ever between two visits |
| BUG-08 day split by opening hours | Pass: night market on the evening day, no 7-hour gap, no overtime, lunch kept |
| BUG-10 infeasible message | Pass for the main sentence ("Các địa điểm đã chọn không vừa…") |
| BUG-22 list fields | Pass: `totalEstimatedCost`, `lateMinutes` present |
| BUG-01 | By decision: BE still returns 201 with `lateMinutes` (428 in the retest); Web/Mobile ask first. `preview` returns `feasible:false` + `DropPlaces` option. |

Not re-tested (UI only): BUG-03/05/07/09/12/14/16/17/18/20/21, the BUG-01 dialog, "Mới 1", "Mới 3", "Mới 4" (regenerate returned `itinerary.no_alternative`, so the success path was not seen).

## 2. Scope: what is still open

| ID | Item | Type |
|---|---|---|
| R1 | BUG-10 remainder: user-visible English messages still returned by BE | Fix |
| R2 | BUG-13 remainder: `Generated itinerary - …` stored by BE and shown by two BE consumers | Decision + small fix |
| R3 | BUG-06 remainder: a 422 still uses a generation slot; the 429 text is English | Decision |
| R4 | BUG-19 remainder: "Sân bay Quốc tế Đà Nẵng" finds nothing in the catalogue | Decision |

Out of scope: BUG-01 policy (decided: ask first, 60 min, 1-day only), BUG-15 (display only, done), BUG-03 and BUG-21 (not defects), FE/Mobile work, schema changes.

## 3. R1 — Vietnamese user-visible messages (BUG-10)

Only `Message`/`title` text changes. **`errorCode` values and HTTP statuses do not change**, so the Web/Mobile mappings keep working
(Web maps `itinerary.no_alternative`, Mobile maps it in `error_mapper.dart`).

| File:line (develop `2817f6e9`) | Current English text | Proposed Vietnamese text |
|---|---|---|
| `ItineraryGenerationService.cs:102, 327` | The itinerary request is invalid. | Yêu cầu lịch trình không hợp lệ. |
| `ItineraryGenerationService.cs:108` | A mandatory location is unavailable. | Có địa điểm đã chọn hiện không dùng được. |
| `ItineraryGenerationService.cs:117` | A mandatory location has an unknown estimated cost. | Có địa điểm đã chọn chưa có giá vé dự kiến nên chưa tính được ngân sách. |
| `ItineraryGenerationService.cs:333` | At least one distinct visit location is required. | Cần ít nhất một địa điểm tham quan khác nhau. |
| `ItineraryGenerationService.cs:339` | A selected visit location is unavailable. | Có địa điểm đã chọn hiện không dùng được. |
| `ItineraryGenerationService.cs:344` | Mandatory locations cannot be removed from an itinerary. | Không thể bỏ địa điểm bạn đã chọn khỏi lịch trình. |
| `ItineraryGenerationService.cs:378` | The selected visit order cannot fit within the selected constraints. | Thứ tự tham quan đã chọn không vừa với các ràng buộc hiện có. |
| `ItineraryGenerationService.cs:181` | The itinerary could not be generated in time. Please try again. | Tạo lịch trình mất quá nhiều thời gian. Vui lòng thử lại. |
| `TripPlanner.cs:137` | The chosen places do not fit the trip budget. | Các địa điểm đã chọn vượt quá ngân sách của chuyến đi. |
| `TripPlanner.cs:154` | No selectable locations were found in the selected area. | Không tìm thấy địa điểm phù hợp trong khu vực đã chọn. |
| `TripPlanner.cs:240` | No places are available for this day. | Không có địa điểm nào dùng được cho ngày này. |
| `TripPlanner.cs:273` | No place can be visited on this day. | Không có địa điểm nào ghé được trong ngày này. |
| `ItineraryVersionService.cs:204` | No other places fit this trip's time, area and budget… | Không còn địa điểm nào khác phù hợp với thời gian, khu vực và ngân sách của chuyến đi. Lịch trình hiện tại đã là phương án tốt nhất. |
| `CreateSchedulingRequestCommandHandler.cs:59` (`RoutingUnavailableMessage`) | The routing service is temporarily unavailable. Please… | Dịch vụ chỉ đường đang tạm thời không khả dụng. Vui lòng thử lại sau. |
| `CreateSchedulingRequestCommandHandler.cs:179`, `CreateTripCommandHandler.cs:371` | Too many itinerary generation requests. Please try again later. | Bạn tạo lịch trình quá nhanh. Vui lòng chờ vài giây rồi thử lại. |
| `CreateSchedulingRequestCommandHandler.cs:679, 1231`, `TripPlanner.cs:267` (fallbacks) | The selected constraints cannot produce an itinerary. | Với các ràng buộc đã chọn, chưa thể tạo lịch trình. |

Not touched: `The itinerary was not found.` / `The trip was not found.` (generic 404 text, no UC-10 screen shows it) and FluentValidation texts such as `'Page' must be greater than '0'` (request-shape errors; the forms validate first).

Tests: 3 + 4 + 2 + 1 + 2 + 1 + 1 + 1 + 2 + 1 + 1 + 1 + 1 + 3 + 6 test files currently assert the English strings (counted by `grep`); each is updated to the new text. No behaviour test changes.

## 4. R2 — Title `Generated itinerary - …` (BUG-13)

**Fact:** Web (`myItinerariesPresentation.ts:79`, `formatTripDisplayTitle.ts:3`) and Mobile (`itinerary_text.dart:64`, `navigation_formatters.dart:24`) match the stored text `Generated itinerary - …` and replace it with a route title such as "Cầu Rồng – Chùa Linh Ứng". The stored text is therefore a **sentinel the clients depend on**. It is written in 5 places (`ItineraryVersionService.cs:207, 376, 611`, `CreateSchedulingRequestCommandHandler.cs:820`, `CreateTripCommandHandler.cs:518`), and existing rows keep it forever.

If BE simply stored a Vietnamese default, the clients' pattern would stop matching and the better route title would be lost (regression), unless both clients are changed in the same release.

**Leaks that do reach users:** `ItineraryShareHandlers.cs:107` (title in the shared-trip message) and `SupportChatLiveDataReader.cs:380` (action label).

| Option | What changes | Risk |
|---|---|---|
| **A (recommended)** | Keep the stored sentinel. Add one helper `ItineraryTitle.ForDisplay(title, startAt)` in BE that turns the sentinel into `Lịch trình dd/MM/yyyy`, and use it only at the two leaks above. | Lowest. No client change, old rows covered. |
| B | Store a Vietnamese default and teach Web + Mobile to match both patterns. | 3 repos, ordered release, old rows still need the old pattern. |
| C | Do nothing (clients already hide it). | Two leaks stay. |

## 5. R3 — Quota used by a 422 (BUG-06)

**Fact (production, 2026-12-19):** after a 422, an immediate create returned `429 planning.generation_cooldown`, `retryAfterSeconds: 11`. Config: `SchedulingRateLimit` `MaxFreshGenerationsPerMinute: 3`, `CooldownSeconds: 15`; `TryAcquireAsync` runs before the solver (`CreateSchedulingRequestCommandHandler.cs:139-145`) and `IGenerateRateLimiter` has no refund.

| Option | What changes | Risk |
|---|---|---|
| **A (recommended)** | Keep the limiter as is (an infeasible request still costs solver time). Only the 429 text becomes Vietnamese (R1). Clients already count down. | None. |
| B | Add a refund for `planning.constraints_infeasible` results (new interface method, Redis + in-memory implementations). | A user can run the solver more often by sending infeasible requests; needs a separate cap. |

## 6. R4 — Airport not found (BUG-19)

**Fact:** `catalog.POIs` (3145 rows) has no Da Nang airport (`name LIKE '%sân bay%' OR '%Airport%'` → only `PNT International Airport`, id 2652). The search no longer returns noise, it returns nothing. The start/end pickers also query Mapbox Search Box when the public token is set (`placeSearchApi.ts`), so an airport can still be chosen as a start address.

| Option | What changes | Risk |
|---|---|---|
| **A (recommended)** | No change; treat as "airport is an address, not a catalogue place". | None. |
| B | Seed an airport POI (data script, no schema change). | Needs coordinates, hours, category and a decision whether it may be a *visit* stop. |
| C | Add alias column + search by alias (schema change, migration via `db-migrate.yml`). | Largest; also needs alias data. |

## 7. Decisions needed

| # | Question | Recommended |
|---|---|---|
| D1 | R1: apply the translations in section 3 as written? | Yes |
| D2 | R2: Option A, B or C? | A |
| D3 | R3: Option A or B? | A |
| D4 | R4: Option A, B or C? | A |

## 8. Acceptance (if D1–D4 follow the recommendations)

- Every message in section 3 is Vietnamese; `errorCode` and status unchanged; `dotnet test` for the touched test files green.
- A shared itinerary and a support-chat action never show `Generated itinerary`; stored titles are unchanged.
- Re-test on production (API): infeasible create → Vietnamese 422; immediate retry → Vietnamese 429 with `retryAfterSeconds`; `no_alternative` → Vietnamese 422.
- No migration, no config change, no FE/Mobile change.

## 9. Plan after approval (not started)

1. `plans/UC-10-qa-residuals-plan.md`, wait for approval.
2. Branch from `develop` (this spec lives on local branch `fix/plan-qa-residuals-spec`, not pushed).
3. TDD per task: R1 (one test file group at a time), then R2 helper + two call sites.
4. `dotnet build`, `dotnet test`, then PR; deploy by merging to `develop`.
