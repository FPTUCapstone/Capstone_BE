# UC-10 đợt 2 (2a, 2b) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Kiểm chứng nhịp độ, cá nhân hóa thời lượng tham quan theo nhịp độ, ưu tiên nhẹ điểm "Nổi bật" kèm lý do hiển thị, và chuẩn bị dữ liệu Tripadvisor, không đổi API, Web, Mobile.

**Architecture:** Năm PR tuần tự, mỗi PR đo được riêng. Thời lượng: một hàm thuần `VisitDurationPolicy` gọi tập trung ngay trước `WithStays` ở mọi nơi dựng `GenerationInput`. Điểm nổi bật: thêm đặc trưng `Notable` vào `PersonalizationBaseScorer` theo công thức tổ hợp lồi, và một phần mới trong `PersonalizedVisitReasons`. Dữ liệu: truy vấn SELECT và seed fill-only, `@DryRun = 1` mặc định.

**Tech Stack:** .NET 10, xUnit + FluentAssertions, SQL Server (database-first, không migration), `tools/benchmarks/weighted-gate`, `tools/benchmarks/solver-comparison`.

**Spec:** `specs/UC-10-phase2-pace-duration-notable-spec.md` (đã duyệt 15/12/2026, gồm mục 13 và 3 quyết định ở mục 1.1). Plan này **không** lập cho PR-6 (tuân thủ Tripadvisor trọn gói); PR-6 chỉ làm sau khi chủ dự án có kết luận điều khoản.

## Global Constraints

- Không code, không commit, không push ngoài PR đang làm. Mỗi PR một nhánh từ `origin/develop` mới nhất, sau khi PR trước merge. Nhánh gợi ý: `feature/uc10-phase2-pace-evidence`, `...-visit-duration-policy`, `...-poi-data`, `...-notable`, `...-tripadvisor-links`. File spec và plan này đi cùng commit đầu của PR-1.
- Không migration, không cột mới, không đổi API, không đổi Web và Mobile. Không lưu nhịp độ lúc tạo lịch.
- Hệ số thời lượng: Relaxed 1,2; Moderate 1,0; Fast 1,0; hợp lệ 0,5–1,5. `hiệu lực = clamp(round5(gốc × hệ số, MidpointRounding.AwayFromZero), 15, 600)`.
- Ranh giới áp hệ số, theo thứ tự thắng: số phút khách gõ (`IsStayCustom`) > điểm bắt buộc (`MandatoryPoiIds`, giữ gốc) > mọi điểm còn lại (nhân hệ số, kể cả điểm khách thêm ở màn sửa).
- `NotableWeight` hợp lệ 0–0,2, mặc định trong code **0**; công thức `(1 − w) × điểm_gốc + w × Notable`; token thẻ `noi bat`. Điểm cơ sở luôn ≤ 1. `appsettings.json` chỉ đặt 0,05 ở commit cuối của PR-4, sau khi AC-B1.3 đạt.
- `VisitDurationPolicy`, `Notable` đặt trong `Scheduling/Personalization/` (không bị băm). Các thư mục bị băm bởi `SolverComparisonReport`: `Scheduling/Common`, `Scheduling/Csp`, `Scheduling/Routing`. Chỉ PR-4 được đụng `Scheduling/Common`, và phải chạy lại `solver-comparison` và commit báo cáo.
- Seed fill-only, `@DryRun = 1` mặc định, idempotent. Chạy seed trên Azure, bật cờ Railway (`Tripadvisor__Enabled` giữ `false`): **hỏi chủ dự án trước**. Azure chỉ SELECT. Không ghi mật khẩu, token, chuỗi kết nối vào bất cứ file nào.
- Test Golden chạy `-c Release`. Lệnh kiểm chứng toàn bộ: `dotnet test TripMate.slnx -c Release --no-restore --filter "Category!=SqlServer&Category!=Redis"` và `dotnet format TripMate.slnx --verify-no-changes --no-restore --include <file .cs đã đổi>`.
- Tên lệnh test dưới đây viết tắt `T <Filter>` = `dotnet test tests/TripMate.Application.UnitTests -c Release --no-restore --filter "FullyQualifiedName~<Filter>"`.

## Quyết định của plan (ghi lại để người duyệt kiểm)

| # | Quyết định | Lý do | Giá nếu sai |
| --- | --- | --- | --- |
| R1 | `ItineraryVersionService` dòng 147 là **tạo lại lịch** (`CreateRegeneratedVersionAsync`); **sửa lịch** (`CreateAdjustedVersionAsync`), gợi ý thêm điểm, lấp chỗ trống và Rerouting đều đi qua `EvaluateStopVariantsAsync` → `BuildEvaluationContextAsync` (dòng 797). Spec ghi dòng 147 là "sửa lịch" là nhầm; plan map đúng và test cả hai. | Đọc code ngày 15/12 | Thấp: chỉ lời văn spec; sửa spec ở commit PR-1 |
| R2 | `TripPlanner`: áp hệ số cho **`suggestions`** (điểm hệ thống chọn, dòng 174–176), ngay khi tạo ứng viên, trước `SuggestionSplitter`. **Không** áp cho `chosen` (điểm bắt buộc, dòng 177–179). | `ChosenPlaceSplitter`/`SuggestionSplitter` không đọc `VisitDurationMinutes`; `RebalanceAsync` chỉ chạy trên `chosen`; chỉ `DayPlanner` đọc thời lượng, nên áp ở `suggestions` làm lịch từng ngày khớp lịch 1 ngày và khớp lần sửa sau (cùng nhịp độ, cùng hàm) | Một ngày của chuyến Thong thả chứa ít điểm hơn một chút |
| R3 | Hệ số mặc định **trong code = 1,0 cho cả ba nhịp độ**; `appsettings.json` đặt Relaxed 1,2 ở task cuối PR-2. | Mọi test và benchmark dựng `new PersonalParamsFactory()` không đổi; chỉ cấu hình thật bật chính sách | Không có |
| R4 | Truy cập qua `PersonalParamsFactory.VisitDurationFactor(TravelerProfile?)` và `WeightedRequestInputsFactory.ApplyVisitDurations(candidates, mandatoryIds, profile)`; cả ba nơi dựng input đã có `inputsFactory`. | Không thêm tham số DI mới | Thấp |
| R5 | Harness nhiều ngày (PR-1): thử chạy `TripPlanner` thật bằng fixture Đà Nẵng. Nếu fixture không đổi được sang `PointOfInterest` trong `TestDbContext` trong một task, **dừng và hỏi** chủ dự án trước khi chuyển sang mô phỏng từng ngày bằng `WeightedGateExecutor`. | Fixture hiện chỉ có `GenerationCandidate` và ma trận đã ghi, không có thực thể POI | PR-1 chậm hơn |

## Review Focus

1. Khách đã gõ phút cho một điểm rồi đổi nhịp độ hoặc sửa điểm khác: số phút đó không được đổi (test ở Task 5).
2. Điểm bắt buộc bị khách xóa rồi thêm lại ở màn sửa, hoặc điểm khách thêm vào thay điểm bắt buộc: không mất ranh giới, không crash (Task 5).
3. `NotableWeight` > 0 với điểm gốc cao nhất và điểm AI = 1: không bao giờ vượt 1, không kích hoạt `Invariant.Check` (Task 9).
4. Lý do "Điểm nổi bật" không bị mất sau `WithTimeOfDay` và không làm câu giải thích nói sai "sở thích" (Task 10).
5. Seed chạy hai lần, và seed chạy khi staff vừa sửa số phút: lần hai không đổi gì, dòng khác 60 không bị đụng (Task 8, 11).

---

## PR-1: bằng chứng nhịp độ (A1)

### Task 1: ghim nhịp độ mặc định và harness nhiều ngày

**Files:**
- Modify: `tests/TripMate.Application.UnitTests/Features/Scheduling/Personalization/PersonalParamsFactoryTests.cs`
- Create: `tests/TripMate.Application.UnitTests/Features/Scheduling/Benchmarks/Weighted/TripPaceEvidence.cs`
- Create: `tests/TripMate.Application.UnitTests/Features/Scheduling/Benchmarks/Weighted/TripPaceEvidenceTests.cs`
- Modify: `tools/benchmarks/weighted-gate/Program.cs` (thêm chế độ `--trip-pace`)
- Modify: `specs/UC-10-phase2-pace-duration-notable-spec.md` (sửa nhầm dòng 147/797 theo R1)

**Interfaces:**
- Produces: `TripPaceEvidence.RunAsync(string repositoryRoot, int hoursPerDay, int days) : Task<TripPaceEvidenceReport>`; `TripPaceEvidenceReport.Rows` gồm `(TravelerPace Pace, int DayNo, int Stops, int TravelMinutes, int RestMinutes, int OvertimeMinutes)` và `Render() : string` (Markdown).

- [ ] **Step 1: Viết test ghim.** Trong `PersonalParamsFactoryTests`: `EffectivePace_NoSavedPace_IsModerate` — `PersonalParamsFactory.EffectivePace(null)` và `EffectivePace(new TravelerProfile { TravelPace = null })` đều bằng `TravelerPace.Moderate`; `EffectivePace` với Relaxed trả Relaxed. Kiểm tra trước xem test tương đương đã có chưa; có rồi thì chỉ đổi tên nếu cần, không viết trùng.
- [ ] **Step 2: Chạy.** `T PersonalParamsFactoryTests` → Expected: PASS (hành vi đã có; test chỉ ghim).
- [ ] **Step 3: Thử khả thi harness (spike, R5).** Trong `TripPaceEvidence`, dựng POI từ `SchedulingBenchmarkScenarioFactory.CreateDaNangV3bData()` vào `TestDbContext` và một `IRouteDurationProvider` phát lại ma trận đã ghi; gọi `TripPlanner.PlanAsync` với `CreateTripCommand` 3 ngày. Nếu không dựng được: **dừng, báo chủ dự án** (R5).
- [ ] **Step 4: Viết test `TripPaceEvidenceTests.EightHourDays_FollowTheD2StopTargets`.** Chạy 3 nhịp độ × 3 ngày × 8 giờ/ngày; assert mỗi ngày có ít nhất một điểm khi còn ứng viên; Relaxed ≤ Moderate ≤ Fast về trung bình số điểm; ghi số điểm từng ngày. Test này **ghi nhận**, assert khoảng D2 (Relaxed 3 ± 1, Moderate 4–6, Fast 6–8) bằng `BeInRange`. Chạy `T TripPaceEvidenceTests`. Expected: FAIL trước khi harness hoàn chỉnh (RED), rồi PASS hoặc cho số liệu lệch (đưa vào báo cáo, không sửa bộ giải).
- [ ] **Step 5: Thêm `--trip-pace [--hours 8] [--days 3]` vào `Program.cs`**, ghi `docs/benchmarks/UC-10-pace-check-<yyyy-MM-dd>.md` gồm bảng số điểm mỗi ngày, di chuyển, nghỉ, phút vượt giờ; mục 8 giờ có cột "Đạt/Lệch D2"; mục 12 giờ ghi "chỉ báo cáo, chưa có chỉ tiêu". Lịch 1 ngày lấy từ `WeightedGateExecutor` hiện có (không viết lại).
- [ ] **Step 6: Chạy tool.** `dotnet run -c Release --project tools/benchmarks/weighted-gate -- --trip-pace --hours 8 --days 3` rồi `--hours 12`. Expected: tệp báo cáo được ghi, không crash.
- [ ] **Step 7: Commit.** `test(uc10): pace evidence harness for trips` (gồm spec, plan, báo cáo).

**Done khi:** báo cáo có kết luận "đạt" (AC-A1.3) hoặc "lệch". Nếu **lệch**: dừng, gửi chủ dự án; chỉ đổi `PaceParams` trong `appsettings.json` + tăng `Personalization.Version` sau khi chủ dự án đồng ý, bằng PR riêng. Không sửa bộ giải.

---

## PR-2: chính sách thời lượng (A2)

### Task 2: cấu hình và hàm thuần `VisitDurationPolicy`

**Files:**
- Modify: `src/TripMate.Application/Features/Scheduling/Personalization/PersonalizationOptions.cs` (thuộc tính + validator)
- Create: `src/TripMate.Application/Features/Scheduling/Personalization/VisitDurationPolicy.cs`
- Modify: `src/TripMate.Application/Features/Scheduling/Personalization/PersonalParamsFactory.cs`, `WeightedRequestInputsFactory.cs`
- Test: `tests/.../Features/Scheduling/Personalization/VisitDurationPolicyTests.cs`

**Interfaces:**
- Produces: `PersonalizationOptions.VisitDurationFactor : Dictionary<TravelerPace, double>` (mặc định cả ba = 1,0); `PersonalParamsFactory.VisitDurationFactor(TravelerProfile? profile) : double`; `internal static class VisitDurationPolicy { int Scale(int originalMinutes, double factor); IReadOnlyList<GenerationCandidate> Apply(IReadOnlyList<GenerationCandidate> candidates, IReadOnlyCollection<long> mandatoryPoiIds, double factor); }`; `WeightedRequestInputsFactory.ApplyVisitDurations(IReadOnlyList<GenerationCandidate> candidates, IReadOnlyCollection<long> mandatoryPoiIds, TravelerProfile? profile) : IReadOnlyList<GenerationCandidate>`.

- [ ] **Step 1: Viết test (RED)** trong `VisitDurationPolicyTests`:
  - `Scale_RoundsToFiveMinutesAwayFromZero`: `Scale(60,1.2)` = 70 (72 làm tròn về 70); `Scale(65,1.2)` = 80 (78 → 80); `Scale(10,1.2)` = 15 (kẹp dưới); `Scale(560,1.2)` = 600 (kẹp trên); điểm giữa tròn lên: `Scale(25,1.5)` = 40 (37,5 → 40, `AwayFromZero`).
  - `Apply_WithFactorOne_ReturnsTheSameListUntouched`: với hệ số 1,0 trả **đúng danh sách gốc** (cùng tham chiếu), nên Moderate/Fast không đổi kể cả số phút lẻ như 62.
  - `Apply_LeavesMandatoryPoisAtTheirOriginalDuration`.
  - `Apply_ScalesEveryOtherCandidate`.
  - `Validator_RejectsFactorOutsideHalfToOneAndAHalf` (0,49 và 1,51 bị từ chối; thiếu khóa nhịp độ bị từ chối; 0,5 và 1,5 hợp lệ).
  - `VisitDurationFactor_UsesModerateWhenNoPaceIsSaved`.
- [ ] **Step 2: Chạy.** `T VisitDurationPolicyTests` → Expected: FAIL (lỗi biên dịch, chưa có kiểu).
- [ ] **Step 3: Cài đặt** theo chữ ký ở trên. `Apply` chỉ tạo bản sao khi `factor != 1.0`. Validator thêm vào `PersonalizationOptionsValidator` (đủ 3 khóa, 0,5–1,5). `ApplyVisitDurations` lấy `factor` từ `_paramsFactory.VisitDurationFactor(profile)`.
- [ ] **Step 4: Chạy** `T VisitDurationPolicyTests` và `T PersonalParamsFactoryTests` → Expected: PASS.
- [ ] **Step 5: Commit.** `feat(uc10): visit duration policy and options`

### Task 3: nối vào luồng tạo lịch và `TripPlanner`

**Files:**
- Modify: `src/TripMate.Application/Features/Scheduling/Create/CreateSchedulingRequestCommandHandler.cs` (quanh dòng 580–590, đối số thứ tư của `BuildInput`)
- Modify: `src/TripMate.Application/Features/Trips/Planning/TripPlanner.cs` (dòng 174–176)
- Test: `tests/.../Features/Scheduling/Create/CreateSchedulingRequestCommandHandlerTests.cs`, `tests/.../Features/Trips/TripPlannerTests.cs`

- [ ] **Step 1: Viết test (RED).** Dựng `PersonalParamsFactory` với `PersonalizationOptions { VisitDurationFactor = Relaxed 1,2 ... }` truyền qua `WeightedRequestInputsFactory`:
  - `Create_Relaxed_GivesOptionalPlacesTheScaledDuration_AndMandatoryTheOriginal` (POI gốc 60 phút: điểm bắt buộc 60, điểm hệ thống chọn 70).
  - `Create_ModerateAndFast_KeepOriginalDurations`.
  - `Plan_Relaxed_ScalesSuggestionsButNotChosenPlaces` ở `TripPlannerTests` (R2): điểm hệ thống chọn trong từng ngày dài `Scale(gốc,1.2)`, điểm bắt buộc giữ gốc.
- [ ] **Step 2: Chạy** `T CreateSchedulingRequestCommandHandlerTests` và `T TripPlannerTests` → Expected: FAIL đúng ở các test mới.
- [ ] **Step 3: Cài đặt.** Create: bọc `matrixCandidates.Select(...ToCandidate...).ToArray()` bằng `inputsFactory.ApplyVisitDurations(..., mandatoryIds, travelerProfile)`. `TripPlanner`: áp cho `suggestions` ngay sau `Select`, dùng `inputsFactory` (di chuyển dòng dựng `inputsFactory` lên trước, giữ nguyên hành vi) và `profile`. `PreviewSchedulingRequestQueryHandler` **không đổi** (chỉ điểm bắt buộc).
- [ ] **Step 4: Chạy** hai bộ test trên → Expected: PASS, kèm toàn bộ test cũ cùng file.
- [ ] **Step 5: Commit.** `feat(uc10): apply visit duration policy on create and trip planning`

### Task 4: nối vào tạo lại, sửa lịch, lấp chỗ trống

**Files:**
- Modify: `src/TripMate.Application/Features/Itineraries/Common/ItineraryVersionService.cs`: `CreateRegeneratedVersionAsync` (trước `WithStays` dòng 142, sau `NormalizeEffectiveDesirabilityScores`); `BuildEvaluationContextAsync` (đọc cả `TravelerProfile` thay vì chỉ `InterestTagsJson` dòng 719–723, áp hàm lên `candidates` trước dòng 797); `SuggestSpareTimeFillAsync` dòng 565–570.
- Test: `tests/.../Features/Itineraries/ItineraryVersionServiceTests.cs`, `ItineraryVersionServiceDraftOverflowTests.cs`, `GetItinerarySuggestionsQueryHandlerTests.cs`, và `tests/TripMate.Api.IntegrationTests/Rerouting/ReroutingAcceptSqlServerTests.cs` (chỉ chạy, không sửa)

**Interfaces:**
- Consumes: `WeightedRequestInputsFactory.ApplyVisitDurations(...)` (Task 2).

- [ ] **Step 1: Viết test (RED)**, mỗi luồng một test, hồ sơ Relaxed + hệ số 1,2, POI gốc 60 phút (AC-A2.3):
  - `Regenerate_ScalesOptionalPlaces_KeepsMandatory` (dòng 147).
  - `Adjust_ScalesAnOptionalPlaceAddedByTheTraveler` (`CreateAdjustedVersionAsync` → `BuildEvaluationContextAsync`; điểm khách thêm không thuộc `MandatoryPoiIds` có `StayDurationMinutes` = 70).
  - `Adjust_KeepsMandatoryPlaceAtOriginalDuration`.
  - `Suggestions_EvaluateWithTheScaledDuration` (`EvaluateStopVariantsAsync`, ở `GetItinerarySuggestionsQueryHandlerTests`).
  - `SpareTimeFill_ReportsTheSimulatedStayNotTheCatalogAverage`: `SpareTimeFillCandidate.StayMinutes` = phút của `simulatedItem` (70), không phải 60.
  - `Reroute_Relaxed_UsesScaledDurationForOptionalPlaces` (qua `EvaluateStopVariantsAsync` có `EvaluationAnchor`).
- [ ] **Step 2: Chạy** `T ItineraryVersionService` và `T GetItinerarySuggestionsQueryHandlerTests` → Expected: FAIL đúng ở các test mới.
- [ ] **Step 3: Cài đặt.** Regenerate: `candidates = inputsFactory.ApplyVisitDurations(candidates, mandatoryIds, travelerProfile)` ngay trước `WithStays`. `BuildEvaluationContextAsync`: dựng `inputsFactory = weightedInputsFactory ?? new WeightedRequestInputsFactory(new PersonalParamsFactory())` như regenerate; load `TravelerProfile` (AsNoTracking) và dùng `profile?.InterestTagsJson` cho `preferenceTokens`; áp hàm lên `candidates` sau bước lọc `IsQualifiedRestCandidate`. `SuggestSpareTimeFillAsync`: `stayMinutes = simulatedItem is null ? poi.AverageVisitDurationMinutes : (int)Math.Round((simulatedItem.PlannedDepartureUtc - simulatedItem.PlannedArrivalUtc).TotalMinutes)`.
- [ ] **Step 4: Chạy** các bộ test trên và `dotnet test tests/TripMate.Api.IntegrationTests -c Release --filter "FullyQualifiedName~Rerouting"` nếu SQL cục bộ sẵn có (nếu không, ghi rõ "chưa chạy" trong báo cáo, không tuyên bố đã qua). Expected: PASS.
- [ ] **Step 5: Commit.** `feat(uc10): apply visit duration policy on regenerate, adjust and fill`

### Task 5: ranh giới, số phút khách gõ và giới hạn thiết kế

**Files:**
- Test: `tests/.../Features/Itineraries/ItineraryVersionServiceDraftOverflowTests.cs`, `tests/.../Features/Itineraries/GetItineraryDetailQueryHandlerTests.cs` (tìm tệp đúng bằng `grep -rn "GetItineraryDetailQueryHandler" tests`)

- [ ] **Step 1: Viết test** (hành vi đã có sau Task 3–4; nếu test đỏ thì đó là lỗi cần sửa ở Task 4):
  - AC-A2.2 `CustomStay_WinsOverPolicyOnRegenerateAdjustAndFill` và `CustomStay_SurvivesPaceChange` (khách gõ 45, đổi nhịp độ sang Relaxed rồi sửa điểm khác: vẫn 45).
  - AC-A2.6 (b) `Adjust_PlaceAddedByTravelerGetsScaledDuration`; (c) `CustomStay_BeatsMandatory`; (d) `RelaxedItineraryCreatedBeforeThePolicy_GrowsByTwentyPercentOnFirstEdit` (lịch tạo với hệ số 1,0, sửa với hệ số 1,2: điểm không bắt buộc 60 → 70; điểm bắt buộc 60 giữ nguyên).
  - Review Focus 2: `Adjust_MandatoryPlaceRemovedThenAddedBack_DoesNotCrashAndKeepsItsDuration`.
  - AC-A2.4: `Relaxed_CompressedByEvaluateStops_StillProducesValidPlan` (điểm 70 phút nén còn ≥ 53, plan hợp lệ); `IsShortened_UsesCatalogDuration`: Relaxed 70 nén xuống 65 và 60 → **không** báo "rút ngắn"; nén xuống 55 → báo; `IsStayCustom` → không bao giờ báo (`GetItineraryDetailQueryHandler` dòng ~201).
- [ ] **Step 2: Chạy** các tệp trên → Expected: PASS. Test đỏ → sửa ở Task 4 (không đổi định nghĩa cờ "rút ngắn", không đổi `ElasticVisitCompression`).
- [ ] **Step 3: Commit.** `test(uc10): duration policy boundaries and known limits`

### Task 6: kiểm chứng benchmark, cấu hình thật

**Files:**
- Modify: `tests/.../Benchmarks/Weighted/WeightedGateBenchmark.cs` (`WeightedGateExecutor.RunAsync` áp `ApplyVisitDurations` với `PersonalParamsFactory(Options.Create(configuration.Personalization))` và nhịp độ của persona, đúng như production)
- Modify: `src/TripMate.Api/appsettings.json` (`SchedulingGeneration:Personalization`: `"VisitDurationFactor": { "Relaxed": 1.2, "Moderate": 1.0, "Fast": 1.0 }`, `"Version": "2026.4"`)
- Create: `docs/benchmarks/UC-10-weighted-gate-<ngày>-duration.md` (+ `.csv`, do tool sinh)

- [ ] **Step 1: Viết test (RED)** `ShippedPaceCalibrationTests.Relaxed_WithShippedDurationFactor_StaysWithinTwoToFourStops` (AC-A2.5): `LoadShipped` rồi chạy persona Relaxed; assert 2–4 điểm. Chạy trước khi đổi `appsettings.json` → PASS với hệ số 1,0 nhưng không chứng minh gì; vì vậy thêm assert `configuration.Personalization.VisitDurationFactor[TravelerPace.Relaxed].Should().Be(1.2)` → FAIL (RED).
- [ ] **Step 2: Cài đặt** `appsettings.json` và executor như trên.
- [ ] **Step 3: Chạy** `T ShippedPaceCalibrationTests` → Expected: PASS (gồm các test D2 hiện có). Rồi `dotnet run -c Release --project tools/benchmarks/weighted-gate -- --label duration` → Expected: exit 0, Moderate và Fast không đổi so với `UC-10-weighted-gate-2026-11-11-g5.md`, Relaxed vẫn 3 ± 1.
- [ ] **Step 4: Kiểm tra băm.** `git diff origin/develop --stat -- src/TripMate.Application/Features/Scheduling/Common src/TripMate.Application/Features/Scheduling/Csp src/TripMate.Application/Features/Scheduling/Routing` phải **rỗng**; chạy `T SolverComparisonReportTests` → PASS (không cần chạy lại `solver-comparison`).
- [ ] **Step 5: Chạy toàn bộ** lệnh ở Global Constraints. Expected: PASS (Golden ở `-c Release`).
- [ ] **Step 6: Commit** và mở PR. Nội dung PR ghi: kịch bản UAT (Thong thả +20% ở lần sửa đầu, đổi nhịp độ rồi sửa, điểm khách thêm dài 1,2 lần).

---

## PR-3: dữ liệu thời lượng và danh sách "Nổi bật" (A3, A4, B3)

### Task 7: truy vấn chỉ đọc

**Files:**
- Create: `database/queries/<ngày>_poi_visit_duration_review.sql` (A3), `database/queries/<ngày>_notable_poi_review.sql` (B3), `database/queries/<ngày>_custom_stay_report.sql` (A4)

- [ ] **Step 1: Viết ba truy vấn SELECT**, không INSERT/UPDATE/DELETE/ALTER. A3: điểm Active, có giờ mở, `avg_visit_duration_minutes = 60`, loại Lưu trú và Ẩm thực; cột id, tên, loại, thẻ, số phút hiện tại, số phút đề xuất theo loại (chỉ điền sẵn). B3: 211 điểm có thẻ "Nổi bật" kèm cờ planner-chọn-được và tỷ lệ trên tổng planner-chọn-được. A4: theo điểm, số lần `is_stay_custom = 1`, trung vị, so trung bình điểm.
- [ ] **Step 2: Chạy** từng truy vấn trên Azure bằng SELECT (đường truy cập đã có; không in mật khẩu). Expected: A3 khoảng 403 dòng (ghi số thực), B3 211 dòng/199 planner-chọn-được.
- [ ] **Step 3: Xuất CSV** vào thư mục tạm, đưa cho nhóm rà **ngoài repo**; không commit dữ liệu rà. Commit chỉ gồm file `.sql`. `docs: add UC-10 phase 2 data review queries`

### Task 8: seed thời lượng (chỉ làm sau khi nhóm rà chốt danh sách)

**Files:**
- Create: `database/seeds/<ngày>_refine_poi_visit_durations.sql`

- [ ] **Step 1: Chờ danh sách đã duyệt** (id → số phút). Chưa có danh sách thì task này dừng, không tự đề xuất rồi áp.
- [ ] **Step 2: Viết seed** theo mẫu `20261213_seed_poi_tripadvisor_links.sql`: `@DryRun = 1` mặc định, bảng tạm nhúng id đã duyệt, chỉ `UPDATE` dòng **còn đúng 60** và nằm trong danh sách, ghi `(id, giá_trị_cũ, giá_trị_mới)` ra bảng tạm in kết quả để hoàn tác, in số dòng đổi, `ROLLBACK` khi dry-run.
- [ ] **Step 3: Kiểm chứng trên SQL Server cục bộ** (không dùng Azure): tạo hai POI (một 60, một 75), chạy dry-run (không đổi), chạy `@DryRun = 0` (chỉ dòng 60 đổi), chạy lần hai (không đổi gì). Expected: đúng như trên (AC-A3.2). Không có SQL cục bộ: ghi "chưa kiểm chứng" và dừng.
- [ ] **Step 4: Commit.** Áp lên Azure **chỉ khi chủ dự án đồng ý**, dry-run trước, rồi SELECT xác nhận (AC-A3.1, A3.2).

---

## PR-4: điểm nổi bật (B1, B2)

### Task 9: `Notable` trong xếp hạng

**Files:**
- Modify: `src/TripMate.Application/Features/Scheduling/Personalization/PersonalizationFeatureBuilder.cs`, `PersonalizationBaseScorer.cs`, `PersonalizationRankingOptions.cs` (+ validator)
- Create: `src/TripMate.Application/Features/Scheduling/Common/NotablePoiTag.cs`
- Test: `tests/.../Personalization/PersonalizationFeatureBuilderTests.cs`, `PersonalizationBaseScorerTests.cs`, `PersonalizationRankingOptionsTests.cs`, `PoiRankingOrchestratorTests.cs`, và test của `GetPoiRecommendationsQueryHandler` (tìm bằng `grep -rn "GetPoiRecommendationsQueryHandler" tests`)

**Interfaces:**
- Produces: `internal static class NotablePoiTag { const string Token = "noi bat"; bool IsNotable(IEnumerable<string> tagNames); }` (dùng `TravelerPreferenceScoring.NormalizePoiPreferenceToken`); `PersonalizationPoiFeatures` thêm tham số cuối `decimal Notable = 0m`; `PersonalizationRankingOptions.NotableWeight : decimal` (mặc định 0m).

- [ ] **Step 1: Viết test (RED)**
  - `NotablePoiTag.IsNotable(["Nổi bật"])` đúng, và `NormalizePoiPreferenceToken("Nổi bật")` bằng `"noi bat"`; thẻ khác sai.
  - AC-B1.1 `Score_WithNotableWeightZero_EqualsTheCurrentScore` (với mọi đặc trưng, kể cả `Notable = 1`).
  - AC-B1.2 `Score_NotablePlaceLeadsByExactlyTheWeight` (hai điểm giống hệt, `w = 0,05` → chênh 0,05) và `Validator_RejectsNotableWeightOutsideZeroToPointTwo` (−0,01 và 0,21 bị từ chối; 0 và 0,2 hợp lệ).
  - AC-B1.5 `Score_NeverExceedsOne` (đặc trưng cao nhất, `Notable = 1`, `w = 0,2`; và `BlendScore` với AI = 1 ≤ 1 qua `PoiRankingOrchestratorTests`; kiểm tra `WeightedRequestInputsFactory.Create` không ném).
  - AC-B1.4 endpoint gợi ý điểm: `w = 0` → thứ tự giống hệt hiện nay; `w > 0` → điểm nổi bật xếp trước điểm giống hệt không nổi bật.
- [ ] **Step 2: Chạy** `T Personalization` → Expected: FAIL (biên dịch/giá trị).
- [ ] **Step 3: Cài đặt.** `Build` tính `Notable = NotablePoiTag.IsNotable(tagNames) ? 1m : 0m` (không đổi chữ ký `Build`, 5 nơi gọi test/benchmark không phải sửa). `Score` = `(1 − NotableWeight) × tổng_năm_thành_phần + NotableWeight × features.Notable`. Validator thêm khoảng 0–0,2; **không** đổi ràng buộc tổng 5 trọng số = 1.
- [ ] **Step 4: Chạy** `T Personalization` và `T GetPoiRecommendations` → Expected: PASS. Chạy cả `T Benchmarks` để chắc benchmark cũ không đổi (mặc định 0).
- [ ] **Step 5: Commit.** `feat(uc10): notable weight in ranking (default 0)`

### Task 10: lý do "Điểm nổi bật"

**Files:**
- Modify: `src/TripMate.Application/Features/Scheduling/Common/PersonalizedVisitReasons.cs`
- Test: `tests/.../Features/Scheduling/PersonalizedVisitReasonsTests.cs`, `tests/.../Features/Scheduling/Explanation/ItineraryExplanationFallbackTests.cs`

**Interfaces:**
- Produces: `PersonalizedVisitReasons.Notable = "Điểm nổi bật"`; `Describe(..., int travelMinutes, bool isNotable = false)`; `Apply` truyền `isNotable: NotablePoiTag.IsNotable(candidate.Tags)`.

- [ ] **Step 1: Viết test (RED)**
  - AC-B2.1 `Describe_NotableOptionalPlaceWithoutInterestMatch_SaysNotableOnly`: kết quả chứa "Điểm nổi bật", **không** chứa "Hợp sở thích"; `isMandatory: true` → không có phần này; thứ tự "Điểm bạn đã chọn · Hợp sở thích · Điểm nổi bật · Đi vào khung giờ đẹp · Gần lộ trình".
  - AC-B2.2 `WithTimeOfDay_KeepsTheNotablePart` và các test `PersonalizedVisitReasonsTests` cũ vẫn gọi được bằng tham số tên.
  - AC-B2.3 ở `ItineraryExplanationFallbackTests`: lý do chỉ có "Điểm nổi bật": điểm có danh mục ra câu `SuggestedWithCategory`, điểm không danh mục ra câu chung; không câu nào chứa "sở thích".
- [ ] **Step 2: Chạy** `T PersonalizedVisitReasonsTests` và `T ItineraryExplanationFallbackTests` → Expected: FAIL.
- [ ] **Step 3: Cài đặt.** `Describe` thêm phần nổi bật cho điểm **không bắt buộc** khi `isNotable`; `WithTimeOfDay` thêm `part == Notable` vào danh sách giữ; chế độ Lexicographic giữ mã tiếng Anh. Không đổi `ItineraryExplanationFallback`.
- [ ] **Step 4: Chạy** hai bộ test trên và `T ItineraryGenerationServiceWeightedUtilityTests` → Expected: PASS.
- [ ] **Step 5: Commit.** `feat(uc10): notable visit reason`

### Task 11: đo AC-B1.3, chạy lại báo cáo bị băm, bật 0,05

**Files:**
- Create: `tests/.../Features/Scheduling/Benchmarks/Weighted/NotableCorpus.cs` (bản sao fixture, **không** sửa `*ScenarioFactory*`)
- Modify: `docs/benchmarks/` (báo cáo `solver-comparison` mới và báo cáo AC-B1.3), `src/TripMate.Api/appsettings.json` (`Personalization:NotableWeight`)

- [ ] **Step 1: Viết `NotableCorpus`**: lấy corpus persona hiện có, gắn thẻ "Nổi bật" cho khoảng 7% ứng viên chọn theo id cố định (ghi danh sách id vào báo cáo).
- [ ] **Step 2: Đo.** `--set "Personalization:NotableWeight=0.05"` qua `weighted-gate` (chế độ `--set` đã có) trước và sau. Expected (AC-B1.3): tỷ lệ điểm nổi bật trong lịch tăng; số điểm khớp sở thích mỗi persona không giảm; D2 vẫn đạt. **Không đạt thì dừng**, giữ mặc định 0 và báo chủ dự án.
- [ ] **Step 3: Chạy lại `tools/benchmarks/solver-comparison`** (đổi `Scheduling/Common`), commit báo cáo; `T SolverComparisonReportTests` → PASS.
- [ ] **Step 4: Chỉ khi B3 đạt** (danh sách "Nổi bật" < 10% planner-chọn-được, AC-B3.1) và Step 2 đạt: đặt `NotableWeight: 0.05` trong `appsettings.json` ở **commit/PR cấu hình riêng**. Chạy toàn bộ lệnh ở Global Constraints → Expected: PASS.

---

## PR-5: mã Tripadvisor (B4, chỉ seed)

### Task 12: seed liên kết

**Files:**
- Create: `database/seeds/<ngày>_seed_poi_tripadvisor_links_notable.sql`

- [ ] **Step 1: Đối chiếu seed 13/12** (SELECT trên Azure): xác định seed `20261213` chưa chạy hay bộ 41 điểm khác bộ 3.141 điểm; ghi kết luận vào mô tả PR (AC-B4.1, điểm 2).
- [ ] **Step 2: Viết seed** theo mẫu `20261213_seed_poi_tripadvisor_links.sql` cho nhóm "Nổi bật": id lấy từ URL công khai, đối chiếu tên + địa chỉ (ghi nguồn đối chiếu trong chú thích), chỉ điền khi `tripadvisor_location_id IS NULL`, `@DryRun = 1` mặc định, bỏ qua tên thiếu/trùng và id đã dùng (`UX_POIs_TripadvisorLocationId`).
- [ ] **Step 3: Kiểm chứng** trên SQL Server cục bộ: dry-run, chạy thật, chạy lần hai (không đổi gì). Không có SQL cục bộ: ghi "chưa kiểm chứng".
- [ ] **Step 4: Commit.** Áp lên Azure chỉ khi chủ dự án đồng ý. **Không bật `Tripadvisor__Enabled`, không đổi Web và Mobile** (quyết định 3).

---

## Self-review

- **Spec coverage:** A1 → Task 1; A2 → Task 2–6 (AC-A2.1 T2–3, A2.2/A2.4/A2.6 T5, A2.3 T3–4, A2.5 T6); A3/A4/B3 → Task 7–8; B1 → Task 9, 11; B2 → Task 10; B4 → Task 12; PR-6 và quyết định 3 → ngoài plan, có chủ đích.
- **Nhất quán kiểu:** `ApplyVisitDurations` (Task 2) là tên duy nhất dùng ở Task 3–4, 6; `NotablePoiTag.IsNotable` (Task 9) dùng ở Task 10; `NotableWeight` giữ nguyên tên.
- **Điểm còn mở cần chủ dự án:** R5 (nếu harness `TripPlanner` không dựng được), danh sách rà thời lượng và "Nổi bật" do nhóm rà, bật `NotableWeight` 0,05, mọi lần áp seed lên Azure.
