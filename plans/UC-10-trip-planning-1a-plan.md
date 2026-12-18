# UC-10 Lập lịch 1a (Backend): Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Điểm khách chọn không còn bị chặn bởi bán kính; không đủ thời gian thì API trả các phương án đi được; có tùy chọn tham quan nhanh hơn và nghỉ trưa.

**Architecture:** Giữ bộ giải hiện có. Thêm một bộ phân tích khả thi chạy lại bộ giải heuristic trên riêng các điểm khách chọn, một endpoint xem trước không lưu dữ liệu, hai cờ lưu trên `SchedulingRequest`, và luật nghỉ trưa đặt trong bộ mô phỏng lịch dùng chung.

**Tech Stack:** .NET (Clean Architecture, MediatR, FluentValidation, EF Core database-first), SQL Server, xUnit + FluentAssertions.

**Spec:** `specs/UC-10-trip-planning-phase1-spec.md` (mục 5.1, 5.2, 5.4, 6). Web và Mobile có kế hoạch riêng sau khi API này xong.

## Global Constraints

- Làm trên nhánh `feature/uc10-flexible-planning` tạo từ `origin/develop` trong worktree `../_wt/Capstone_BE_uc10_1a`. Không đụng bản checkout chính (đang có file TM-300 chưa commit).
- Chép `specs/UC-10-trip-planning-phase1-spec.md` và file kế hoạch này từ checkout chính sang worktree trước Task 1.
- Không dùng EF migration. Script SQL idempotent trong `database/migrations/`.
- `POST /api/v1/scheduling-requests` giữ tương thích: client không gửi trường mới thì hành vi cũ, mã băm yêu cầu cũ không đổi.
- Giữ tối đa 6 điểm tự chọn, 60–960 phút.
- Rút ngắn tham quan: tối đa 25%, sàn 30 phút, ăn uống 35 phút (`ElasticVisitCompression`).
- Đi sớm nhất 05:00 giờ địa phương, không ở quá khứ. Về muộn không qua ngày hôm sau.
- Nghỉ trưa 45 phút, bắt đầu 11:00–13:00, chỉ khi chuyến bao trọn 11:30–13:30.
- Xem trước: 20 lần mỗi phút mỗi người, không lưu gì, không gọi AI.
- `.editorconfig`: `insert_final_newline = false`.
- Commit theo `<type>(trip): ...`. Chỉ commit khi người dùng đã cho phép thực thi kế hoạch; không push, không mở PR khi chưa được yêu cầu.

## Review Focus

1. Ngân sách có đặt, một điểm chọn không rõ giá: báo đúng điểm đó (`UnknownCost`), không đề nghị tăng ngân sách. (Task 4)
2. Điểm đóng cửa đúng thứ đó: không có "về muộn" hay "đi sớm", nằm trong `BlockedPlaces`. (Task 4)
3. Chuyến hôm nay: "đi sớm" không đề xuất giờ đã qua. (Task 4)
4. Phương án nào API trả ra thì gửi lại để tạo phải thành công, kể cả sau làm tròn 15 phút. (Task 5)
5. Client cũ (không gửi `allowShorterVisits`, `lunchBreak`) nhận lịch như trước và mã băm không đổi. (Task 2)

## File Structure

| File | Việc |
|---|---|
| `Application/Features/Scheduling/Create/*` | Bỏ chặn bán kính, nhận hai cờ |
| `Application/Features/Itineraries/Common/ItineraryVersionService.cs` | Bỏ chặn bán kính khi sửa, dùng hai cờ |
| `Application/Features/Scheduling/Common/ShorterVisitFitter.cs` (mới) | Rút ngắn vừa đủ |
| `Application/Features/Scheduling/Common/SubsetRouteDurationProvider.cs` (mới) | Trả ma trận con, không gọi lại Mapbox |
| `Application/Features/Scheduling/Common/LunchBreakPolicy.cs` (mới) | Luật nghỉ trưa |
| `Application/Features/Scheduling/Preview/*` (mới) | Phân tích khả thi, query, DTO |
| `Domain/Entities/SchedulingRequest.cs`, `Infrastructure/.../SchedulingRequestConfiguration.cs` | Hai cột mới |
| `Api/Controllers/V1/SchedulingRequestsController.cs`, `Api/Common/SchedulingPreviewRateLimiter.cs` (mới) | Endpoint |

Đường dẫn trên tính từ `src/TripMate.*`. Test đơn vị nằm trong `tests/TripMate.Application.UnitTests/Features/`.

---

### Task 1: Điểm khách chọn không bị giới hạn bán kính

**Files:**
- Modify: `Create/CreateSchedulingRequestCommandHandler.cs` (bộ lọc `selectablePois`, khoảng dòng 478–495)
- Modify: `Itineraries/Common/ItineraryVersionService.cs` (bộ lọc `eligiblePois` ~dòng 86–93; đường đánh giá điểm khách tự sắp ~dòng 425–445)
- Test: `Scheduling/Create/CreateSchedulingRequestCommandHandlerTests.cs`, `Itineraries/ItineraryVersionServiceTests.cs`, `Itineraries/ItineraryVersionServiceRerouteTests.cs`
- Test (SQL): `Api.IntegrationTests/Itineraries/ItineraryMutationSqlServerTests.cs:132`, `Api.IntegrationTests/PointsOfInterest/SearchSelectablePoisSqlServerTests.cs:222-241`

**Interfaces:** Produces: điểm trong `MandatoryPoiIds` hoặc điểm khách tự thêm không bị loại vì khoảng cách. Gợi ý hệ thống vẫn trong bán kính.

- [ ] **Step 1: Đổi test cũ sang hành vi mới (chúng đang khóa việc từ chối)**
  - `Handle_MandatoryPoiOutsideSearchArea_ReplaysStoredFailureForSameKey`, `Handle_MandatoryPoiOutsideBoundingBox_IsLoadedAndReturnsControlledInfeasible`: điểm ở xa nhưng đi kịp thì `result.IsSuccess.Should().BeTrue()` và `VisitPoiIds(result.Value).Should().Contain(farPoi.Id)`. Giữ phần kiểm tra "replay lỗi cùng khóa" bằng một nguyên nhân khác: điểm bị `TryDeactivate`.
  - `CreateAdjustedVersion_PlaceOutsideTheSearchArea_IsRejectedWithItsReason` đổi tên thành `CreateAdjustedVersion_PlaceOutsideTheSearchArea_IsAcceptedWhenItFits`; dùng điểm cách khoảng 30 km, assert thành công và có `faraway.Id`.
  - Hai chỗ còn lại assert `StopInfeasibilityReasons.OutsideRadius` (dòng ~912 và test reroute dòng ~80): assert thành công, hoặc `ExceedsEndTime` nếu điểm đó thật sự không kịp.
- [ ] **Step 2: Thêm test chặn hồi quy** `Handle_OptionalPoiOutsideRadius_IsNeverSuggested`: một điểm trong bán kính, một điểm ngoài, không chọn bắt buộc; `VisitPoiIds` không chứa điểm ngoài.
- [ ] **Step 3: Chạy, thấy fail** — `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~CreateSchedulingRequestCommandHandlerTests|FullyQualifiedName~ItineraryVersionService"`
- [ ] **Step 4: Sửa bộ lọc.** Điều kiện khoảng cách thành `chosenIds.Contains(poi.Id) || distance <= radius`. Ở đường sửa lịch, `chosenIds` là `keepIds`, và `LoadRelevantActivePoisAsync` phải nhận `keepIds` thay cho `mandatoryIds`. Thông báo lỗi còn lại: `"A mandatory location is unavailable."`.
- [ ] **Step 5: Cập nhật hai test SQL** theo cùng hành vi (điểm xa được nhận; nếu muốn giữ ca 422 thì dùng `availableMinutes = 60` và điểm cách xa hàng chục km đi bộ).
- [ ] **Step 6: Chạy lại, PASS**
- [ ] **Step 7: Commit** `fix(trip): let traveler-chosen places ignore the search radius`

### Task 2: Hai tùy chọn mới được lưu cùng yêu cầu

**Files:**
- Create: `database/migrations/20261210_add_scheduling_request_flexibility.sql`, `database/migrations/rollback/` cùng tên
- Modify: `database/tripmate_schema_v7.sql` (bảng `planning.SchedulingRequests`)
- Modify: `Domain/Entities/SchedulingRequest.cs`, `SchedulingRequestConfiguration.cs`
- Modify: `Create/CreateSchedulingRequestCommand.cs`, handler (`CanonicalSchedulingRequest`, `ComputeRequestHash`, `ReserveAsync`), `Api/Controllers/V1/Requests/CreateSchedulingRequest.cs`, controller
- Modify: `Scheduling/Common/GenerationInput.cs`
- Test: `Domain/SchedulingRequestTests.cs`, handler tests

**Interfaces — Produces:**
- `CreateSchedulingRequestCommand(..., string? StartLocationName = null, bool AllowShorterVisits = false, bool LunchBreak = false)`
- `SchedulingRequest.Create(..., string? startLocationName = null, bool allowShorterVisits = false, bool lunchBreak = false)`; thuộc tính `AllowShorterVisits`, `LunchBreak`
- `GenerationInput(..., IReadOnlySet<string>? LovedCategories = null, bool LunchBreak = false)`
- Cột `allow_shorter_visits BIT NOT NULL DEFAULT 0`, `lunch_break BIT NOT NULL DEFAULT 0`

- [ ] **Step 1: Test fail**
```csharp
// handler tests, cạnh test mã băm đã có
CreateSchedulingRequestCommandHandler.ComputeRequestHash(legacy with { AllowShorterVisits = false, LunchBreak = false })
    .Should().Be(pinnedLegacyHash);
CreateSchedulingRequestCommandHandler.ComputeRequestHash(legacy with { AllowShorterVisits = true }).Should().NotBe(pinnedLegacyHash);
CreateSchedulingRequestCommandHandler.ComputeRequestHash(legacy with { LunchBreak = true }).Should().NotBe(pinnedLegacyHash);
```
và `Handle_PersistsFlexibilityChoicesOnTheRequest`: gửi cả hai `true`, đọc `context.SchedulingRequests.Single()` thấy cả hai `true`.
- [ ] **Step 2: Chạy, thấy fail (không biên dịch được)**
- [ ] **Step 3: Thêm thuộc tính, ánh xạ cột, truyền qua command → entity → `GenerationInput`.** Mã băm chỉ nối `|shorterVisits` / `|lunchBreak` khi `true`.
- [ ] **Step 4: Viết SQL** theo khuôn `20261205_add_itinerary_boundary_legs_and_start_label.sql` (`SET XACT_ABORT ON`, kiểm tra bảng, `COL_LENGTH ... IS NULL`, ràng buộc default có tên `DF_SchedulingRequests_AllowShorterVisits`, `DF_SchedulingRequests_LunchBreak`); rollback xóa constraint rồi cột; thêm hai cột vào schema v7.
- [ ] **Step 5: PASS** — `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~SchedulingRequest"`
- [ ] **Step 6: Commit** `feat(db): store shorter-visit and lunch-break choices`

### Task 3: Tham quan nhanh hơn

**Files:**
- Create: `Scheduling/Common/ShorterVisitFitter.cs`
- Modify: create handler (sau khi dựng `input`), `ItineraryVersionService.cs` (đường tạo lại, `GenerationInput` ~dòng 135)
- Test: `Scheduling/Common/ShorterVisitFitterTests.cs`, handler tests

**Interfaces:**
- Consumes: `AllowShorterVisits`, `ElasticVisitCompression.ApplyCompression(input, ids, neededMinutes)`
- Produces: `public static Task<GenerationInput?> ShorterVisitFitter.TryFitAsync(GenerationInput chosenOnly, IRouteDurationProvider routing, SchedulingGenerationOptions options, CancellationToken ct)` — `chosenOnly.Candidates` chỉ gồm điểm bắt buộc. Trả `chosenOnly` nếu đã vừa; bản rút ngắn nếu rút thì vừa; `null` nếu vẫn không vừa.

- [ ] **Step 1: Test fail** (dựng `GenerationInput` như `DiningRestTests.Scenario`, ma trận 5 phút mỗi chặng, `TransitionBufferMinutes` mặc định)
  - `Fits_ReturnsTheSameDurations`: 2 điểm 60 phút, cửa sổ 480 → thời lượng không đổi.
  - `Overflow_ShortensOnlyAsMuchAsNeeded`: 2 điểm 120 phút, cửa sổ vừa thiếu 20 phút → không `null`, tổng giảm ≥ 20 và < 60, mỗi điểm ≥ 90.
  - `BeyondTwentyFivePercent_ReturnsNull`: cửa sổ thiếu 90 phút → `null`.
- [ ] **Step 2: Fail**
- [ ] **Step 3: Viết fitter**, theo đúng thứ tự đang dùng ở `ItineraryVersionService` ~dòng 530–560: đo phần thừa bằng lượt chạy nới cửa sổ, thử rút theo tỷ lệ, rồi thử rút tối đa. Chạy bằng `GenerateAsync` (không cố định thứ tự).
- [ ] **Step 4: Nối vào create và tạo lại.** Khi cờ bật và có điểm bắt buộc: dựng `chosenOnly` từ `input`, gọi fitter, thay `VisitDurationMinutes` của các điểm bắt buộc trong `input.Candidates`. `null` thì giữ nguyên (sẽ báo không khả thi như cũ). Test handler `Handle_AllowShorterVisits_FitsAChosenPlaceThatWouldOverflow`: cờ tắt thì `IsFailure`, cờ bật thì thành công và `StayDurationMinutes < 120`.
- [ ] **Step 5: PASS**
- [ ] **Step 6: Commit** `feat(trip): shorten chosen visits only when the traveler allows it`

### Task 4: Phân tích khả thi và các phương án

**Files:**
- Create: `Scheduling/Common/SubsetRouteDurationProvider.cs`, `Scheduling/Preview/PlanFeasibility.cs`, `Scheduling/Preview/PlanFeasibilityAnalyzer.cs`
- Test: `Scheduling/Preview/PlanFeasibilityAnalyzerTests.cs`

**Interfaces — Produces:**
```csharp
public enum PlanOptionKind { ShorterVisits, EndLater, StartEarlier, DropPlaces, IncreaseBudget }
public sealed record ShortenedVisit(long PoiId, int FromMinutes, int ToMinutes);
public sealed record PlanOption(
    PlanOptionKind Kind, DateTimeOffset StartAtUtc, int AvailableMinutes, IReadOnlyList<long> MandatoryPoiIds,
    bool AllowShorterVisits, decimal? BudgetVnd, DateTimeOffset EndAtUtc,
    IReadOnlyList<ShortenedVisit> ShortenedVisits, IReadOnlyList<long> DroppedPoiIds);
public sealed record BlockedPlace(long PoiId, string PoiName, string Reason, TimeOnly? ClosesAt);
public sealed record PlanFeasibility(
    bool Feasible, int? RequiredMinutes, IReadOnlyList<PlanOption> Options, IReadOnlyList<BlockedPlace> BlockedPlaces);

public sealed class PlanFeasibilityAnalyzer(IRouteDurationProvider routing, SchedulingGenerationOptions options, DateTimeOffset nowUtc)
{
    public Task<PlanFeasibility> AnalyzeAsync(GenerationInput chosenOnly, CancellationToken ct);
}

// Trả ma trận con của một ma trận đã có, khớp điểm theo RoutePoint.
public sealed class SubsetRouteDurationProvider(IReadOnlyList<RoutePoint> points, RouteDurationMatrix matrix) : IRouteDurationProvider;
```
`Reason` dùng `StopInfeasibilityReasons`, thêm `"Unreachable"`, `"UnknownCost"`, `"Accommodation"`.

Analyzer luôn chạy `SchedulingSolverMode.Heuristic` (giữ nguyên hai buffer của `options`): lúc tạo thật, lịch heuristic là lưới an toàn của CSP, nên "xem trước vừa" kéo theo "tạo được".

Cách tính từng phương án, chỉ đưa vào khi lượt chạy thử thành công, theo đúng thứ tự này:

| Loại | Cách thử |
|---|---|
| `ShorterVisits` | `ShorterVisitFitter` |
| `EndLater` | Chạy với cửa sổ nới = min(960, số phút tới 23:59 địa phương). Lấy giờ về, làm tròn lên 15 phút, chạy lại; fail thì cộng thêm 15 tới trần |
| `StartEarlier` | Giữ giờ về cũ; lùi giờ đi từng 30 phút tới 05:00 hoặc `nowUtc`; lấy lượt đầu tiên thành công |
| `DropPlaces` | Bỏ k điểm, k = 1, 2, …; dừng ở k đầu tiên có kết quả; tối đa 3 phương án, xếp theo giờ về sớm nhất; không bao giờ bỏ hết |
| `IncreaseBudget` | Chỉ khi có ngân sách và mọi điểm đều rõ giá: chạy không ngân sách; `BudgetVnd` = tổng chi phí |

`RequiredMinutes` lấy từ lượt nới cửa sổ, làm tròn lên 15; `null` khi lượt đó cũng fail. `BlockedPlaces`: điểm đứng một mình với cửa sổ nới mà vẫn fail; lấy lý do bằng `FixedOrderDiagnosis`.

- [ ] **Step 1: Test fail** (start `2026-11-10T08:00+07:00`, thứ Ba; `nowUtc` = ngày hôm trước)
  - `Fits_IsFeasibleWithoutOptions` → `Feasible`, `Options` rỗng.
  - `ThreeFarPlaces_OfferEndLaterAndDrop`: 3 điểm 120 phút, mỗi chặng 90 phút, 480 phút → `Feasible == false`, `RequiredMinutes > 480`, có `EndLater` và `DropPlaces`; mọi `DropPlaces` bỏ đúng 1 điểm.
  - `SmallOverflow_ShorterVisitsComesFirst` → `Options[0].Kind == ShorterVisits` và `ShortenedVisits` không rỗng.
  - `ClosedThatDay_IsBlocked_AndOffersNoTimeShift`: một điểm không có giờ mở thứ Ba → nằm trong `BlockedPlaces`; không có `EndLater`/`StartEarlier`; có `DropPlaces` bỏ đúng điểm đó.
  - `TripToday_NeverStartsInThePast`: `nowUtc` = 07:40 địa phương cùng ngày → mọi `StartEarlier.StartAtUtc >= nowUtc` (ở đây là không có phương án này).
  - `UnknownCostWithBudget_IsBlocked_WithoutBudgetRaise` → `Reason == "UnknownCost"`, không có `IncreaseBudget`.
  - `OverBudget_OffersTheNeededBudget` → `IncreaseBudget.BudgetVnd == tổng giá`.
  - `TwoDropsNeeded_StillOffersAnOption`: bỏ 1 điểm chưa đủ → có `DropPlaces` với `DroppedPoiIds.Count == 2`.
  - `ReusesOneMatrix`: `SubsetRouteDurationProvider` trả đúng phút cho tập con, thứ tự đảo.
- [ ] **Step 2: Fail**
- [ ] **Step 3: Viết hai lớp.** Analyzer gọi routing một lần cho toàn bộ điểm rồi dùng `SubsetRouteDurationProvider` cho mọi lượt thử.
- [ ] **Step 4: PASS** — `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~PlanFeasibilityAnalyzerTests"`
- [ ] **Step 5: Commit** `feat(trip): work out feasible options for chosen places`

### Task 5: Endpoint xem trước

**Files:**
- Create: `Scheduling/Preview/PreviewSchedulingRequestQuery.cs`, `...Validator.cs`, `...Handler.cs`, `Api/Common/SchedulingPreviewRateLimiter.cs`
- Modify: `SchedulingRequestsController.cs`, `Program.cs` (cạnh policy `TourItineraryWarningsRateLimiter`)
- Test: `Scheduling/Preview/PreviewSchedulingRequestQueryHandlerTests.cs`, một test HTTP trong `Api.IntegrationTests`

**Interfaces:**
- Consumes: `PlanFeasibilityAnalyzer`, `CreateSchedulingRequestCommandHandler.ToCandidate`
- Produces: `public sealed record PreviewSchedulingRequestQuery(CreateSchedulingRequestCommand Request) : IRequest<Result<PlanFeasibility>>`; `POST /api/v1/scheduling-requests/preview` (body như tạo lịch, không cần `Idempotency-Key`) trả 200 `PlanFeasibility`; `SchedulingPreviewRateLimiter { PolicyName = "scheduling-preview"; PermitLimit = 20; Window = 1 phút }`

Handler: validator dùng lại `CreateSchedulingRequestCommandValidator` qua `SetValidator` (controller điền `IdempotencyKey = Guid.NewGuid()`). Không có điểm bắt buộc → `Feasible = true`. Chỉ tải điểm bắt buộc và điểm kết thúc. Điểm không còn hoạt động, thiếu giờ mở, hoặc là lưu trú → `BlockedPlaces` (`Inactive` / `NoOpeningHours` / `Accommodation`), phân tích phần còn lại và gộp thành phương án `DropPlaces`. Phương tiện không hỗ trợ và lỗi routing trả cùng mã lỗi như khi tạo.

- [ ] **Step 1: Test fail**
  - `Preview_NeverWritesAnything`: sau khi gọi, `SchedulingRequests` và `Itineraries` đều 0, provider xếp hạng AI không được gọi.
  - `Preview_UnavailableChosenPlace_IsReportedAndDroppable`.
  - `EveryOffer_CanBeCreated`: dựng ca 3 điểm xa; với **mỗi** `PlanOption`, gửi `CreateCommand` với `StartAt`, `AvailableMinutes`, `MandatoryPoiIds`, `AllowShorterVisits`, `BudgetVnd` của phương án → `IsSuccess`. Lặp lại với `LunchBreak = false`, và với `SolverMode = Csp`.
  - HTTP: Traveler nhận 200; chưa đăng nhập 401; lần thứ 21 trong một phút nhận 429.
- [ ] **Step 2: Fail**
- [ ] **Step 3: Viết query, handler, endpoint, policy.**
- [ ] **Step 4: PASS**
- [ ] **Step 5: Commit** `feat(api): preview whether chosen places fit before creating`

### Task 6: Nghỉ trưa

**Files:**
- Create: `Scheduling/Common/LunchBreakPolicy.cs`
- Modify: `ItineraryScheduleEvaluator.cs` (vòng lặp, trước đoạn `NeedsRest`), `OptionalRouteOptimizer.cs` (hai chỗ gọi `NeedsRest`, ~dòng 585 và 665), `GeneratedItineraryInvariantValidator.cs`, `Itineraries/Common/RestStopReasons.cs`, `ItineraryVersionService.cs` (hai chỗ `new GenerationInput`: truyền `LunchBreak: request.LunchBreak`)
- Test: `Scheduling/LunchBreakTests.cs`

**Interfaces — Produces:**
```csharp
public static class LunchBreakPolicy
{
    public const int DurationMinutes = 45;
    public static bool Applies(GenerationInput input);   // LunchBreak, đi ≤ 11:30 và đi + AvailableMinutes ≥ 13:30 (cùng ngày)
    public static DateTimeOffset? StartAt(GenerationInput input, DateTimeOffset readyAtUtc, DateTimeOffset? nextVisitDepartureUtc);
    public static bool IsLunchMeal(GenerationCandidate candidate, DateTimeOffset arrivalUtc, TimeZoneInfo timeZone); // ăn uống, giao với 11:00–14:00
}
```
`RestStopReasons.LunchCode = "Lunch break"`, `RestStopReasons.Lunch = "Nghỉ ăn trưa"`.

Luật của `StartAt` (gọi sau mỗi lượt tham quan; trả giờ bắt đầu nếu phải nghỉ ngay):

1. Không `Applies`, hoặc `readyAt` sau 13:00 → `null`.
2. `readyAt` trước 11:30 và lượt kế kết thúc ≤ 13:00 (hoặc không còn lượt kế) → `null`.
3. Bắt đầu = max(`readyAt`, 11:00). Phải chờ quá 30 phút → `null` (lượt tham quan dài đó coi như đã gồm bữa trưa).

Nghỉ trưa là mục `Rest` không có POI; sau đó đặt `continuousMinutes = 0`, `restCount++`, nên không thêm điểm nghỉ tự động ngay sau. Đã `IsLunchMeal` thì không thêm nữa.

- [ ] **Step 1: Test fail** (đi 08:00, 540 phút, buffer mặc định, chặng 5 phút)
  - `AddsLunchBetweenMorningAndAfternoonVisits`: hai điểm 180 phút → đúng một mục `Lunch break`, dài 45, giờ bắt đầu địa phương trong [11:00, 13:00].
  - `ChosenLunchMeal_ReplacesTheBreak`.
  - `AfternoonTrip_HasNoLunch` (đi 13:00).
  - `LongVisitAcrossNoon_HasNoLunch` (một điểm 330 phút).
  - `LunchCountsAsRest`: `RestPreference.Auto` → tổng số mục `Rest` là 1.
  - `Off_KeepsTheOldPlan`: `LunchBreak = false` → kết quả bằng hệt trước.
  - `LunchPushingPastTheWindow_IsInfeasible`.
  - Chạy cùng ca đầu qua `GenerateAsync` ở `Heuristic` và `Csp`; validator không ném.
- [ ] **Step 2: Fail**
- [ ] **Step 3: Viết policy rồi gọi từ ba nơi mô phỏng/kiểm tra.** Validator phải đòi mục trưa đúng giờ `StartAt` trả ra và từ chối mục trưa thừa.
- [ ] **Step 4: PASS** — `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~Scheduling"`
- [ ] **Step 5: Commit** `feat(trip): keep a lunch break in day plans that cross noon`

### Task 7: Kiểm chứng toàn bộ

- [ ] **Step 1:** `dotnet build` → 0 lỗi, không cảnh báo mới.
- [ ] **Step 2:** Tạo lại báo cáo bộ giải (bắt buộc vì đổi `Scheduling/Common`, ~8 phút): `dotnet run -c Release --project tools/benchmarks/solver-comparison -- --label=uc10-1a`
- [ ] **Step 3:** `dotnet test` → toàn bộ PASS. Test SQL Server và Redis có thể skip ở máy local; ghi rõ số skip. Khôi phục snapshot Golden bị viết lại: `git checkout -- tests/TripMate.Application.UnitTests/Features/Scheduling/Golden`
- [ ] **Step 4:** Đo thời gian một lần xem trước với 6 điểm (ca xấu nhất) và ghi vào mô tả PR.
- [ ] **Step 5:** Commit phần còn lại: `chore(trip): refresh solver comparison report`
- [ ] **Step 6:** Hỏi người dùng: mở PR, giữ nhánh, hay làm tiếp. Nhắc: chạy migration `20261210` trên Azure qua `db-migrate.yml` **trước khi merge**.