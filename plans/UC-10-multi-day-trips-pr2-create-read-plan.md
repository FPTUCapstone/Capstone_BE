# UC-10 chuyến nhiều ngày, PR 2: tạo và đọc chuyến

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (làm trong phiên này) hoặc superpowers:subagent-driven-development. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Tạo và đọc chuyến 2–4 ngày (`POST /api/v1/trips`, `GET /api/v1/trips/{id}`, ba trường mới và `groupTrips` trên lịch), sau cờ `Trips__Enabled` mặc định tắt.

**Architecture:** `Features/Trips` mới, theo mẫu giữ chỗ ba pha của API tạo lịch một ngày. Phần "xếp một ngày" được tách khỏi handler hiện có để hai bên dùng chung. Mỗi ngày là một `SchedulingRequest` + `Itinerary`, lưu trong một giao dịch.

**Tech Stack:** .NET, MediatR, EF Core (Database-First), SQL Server, xUnit.

**Spec:** `specs/UC-10-multi-day-trips-spec.md` (mục 5.1, 5.2, 6, 7, 10).

**Nhánh:** `feature/uc10-multi-day-trips-create-read`, worktree `_wt/Capstone_BE_trips2`, từ `origin/develop` `54547c58`.

## Câu hỏi đã chốt (13/12/2026: duyệt kế hoạch, Q1–Q5 theo đề xuất)

| # | Câu hỏi | Đề xuất (kế hoạch đang viết theo) |
| --- | --- | --- |
| Q1 | **Điểm về của ngày cuối khi có nơi ở và không chọn điểm kết thúc.** Spec: về điểm xuất phát (một tọa độ). Bảng `SchedulingRequests` chỉ lưu được "điểm kết thúc là một POI" hoặc "quay về điểm đi của chính ngày đó" (`CK_SchedulingRequests_EndChoice`); ngày cuối đi từ nơi ở nên cả hai đều sai. | **Không migration:** ngày cuối lưu `return_to_start = 1`; một hàm chung `TripDayEnd` đọc điểm xuất phát từ request Ngày 1 cùng chuyến, dùng ở 4 chỗ đang đọc điểm về. Cách khác: PR migration riêng thêm `end_latitude`, `end_longitude`, `end_location_name` và sửa CHECK (dữ liệu sạch hơn, thêm một lần `db-migrate`). |
| Q2 | Một ngày có điểm chọn làm **vượt giờ** (nhưng chưa quá 24:00): có chuyển sang ngày khác còn chỗ không? | **Có.** Chuyển nếu ngày nhận vẫn trong giờ; không ngày nào nhận được thì giữ lại, thành bản nháp vượt giờ. |
| Q3 | **Chia ngân sách.** Chia đều tuyệt đối thì một ngày có điểm đắt báo không đủ tiền dù cả chuyến đủ. | Giữ trước tiền cho điểm khách chọn, chia đều phần còn lại cho các ngày chưa xếp. |
| Q4 | Khu vực **không đủ địa điểm** cho mọi ngày (có ngày không có điểm nào). | Từ chối cả chuyến (422, ghi số ngày) để khách giảm số ngày hoặc tăng bán kính. Không lưu ngày trống. |
| Q5 | `groupTrips=true`: **dòng của chuyến** hiện gì? | Bấm vào mở ngày đang dẫn đường, nếu không thì hôm nay (trước ngày đi: Ngày 1; sau ngày cuối: ngày cuối). Thời gian từ Ngày 1 đến ngày cuối, số điểm là tổng. Trạng thái: có ngày `Active` thì `Active`; không thì có `Draft` thì `Draft`; không thì tất cả `Cancelled` thì `Cancelled`; còn lại `Completed`. |

## Bổ sung khi duyệt (13/12/2026)

1. `TripDayEnd.ResolveAsync` trả cả `Address` khi điểm về là POI, để `EndLocation.Address` không mất ở GetDetail, Accept, AdjustItems, Regenerate.
2. `groupTrips=true`: tính trạng thái hiệu lực (phiên đã đi hết, `RouteFinishedReason`) cho **mọi ngày** rồi mới gộp; `Trips.title` có thì dùng làm tiêu đề dòng gộp.
3. `Trip.Reserve` tạo sẵn trạng thái đã giữ chỗ (`ownerId`, `leaseExpiresAtUtc`, `generation_attempt = 1`), khớp `CK_Trips_GenerationReservation`.
4. Validator so **giờ bắt đầu Ngày 1** với hiện tại theo `TimeZoneId` (như `NotInPast` của lịch đơn), không chỉ so ngày.
5. Hợp đồng API ghi rõ mức sàn ngân sách ngày 0,01. `SuggestionSplitter`: pool ít thì trước hết mỗi ngày chưa có điểm chọn được ít nhất một điểm mở cửa.

## Quyết định kỹ thuật trong kế hoạch

- **Lỗi tạm thời** (Mapbox, hết thời gian xếp, mất kết nối): như API một ngày, gửi lại cùng key được tính lại. Bảng `Trips` không có `Pending`, nên để `Processing` với hạn giữ chỗ = bây giờ. Chỉ lỗi "không xếp được" mới thành `Failed`.
- **Hạn giữ chỗ:** giữ 60 giây (`SchedulingReservation:LeaseDuration`), **gia hạn trước mỗi bước** (xếp hạng, từng ngày ở mỗi pha). Mất chỗ thì dừng, không lưu. Không thêm cấu hình.
- **Mapbox:** mỗi ngày một bảng tối đa 25 điểm (≤ 23 ứng viên), mọi lần thử trong ngày đọc lại bảng đó. Bước chia điểm chọn dùng bảng nhỏ chỉ gồm điểm chọn (≤ 8 điểm). Chuyến 4 ngày ≤ 4 × (625 + 64) = 2.756 element.
- **Lấp giờ trống của bản nháp vượt giờ:** chỉ lấy từ ứng viên của chính ngày đó (lịch một ngày tải thêm điểm dọc đường), để không trùng ngày khác và không tốn thêm element.
- **Số ứng viên AI** giữ 60 (`MaxProviderCandidates`), nên chuyến 4 ngày có khoảng 15 gợi ý mỗi ngày (spec ước 17).
- **Lời giải thích:** lưu câu mẫu; `AiExplanation:BackgroundEnabled` bật thì đưa từng ngày vào hàng chờ. Không gọi AI giải thích đồng bộ (4 ngày × tối đa 20 giây).
- **Dữ liệu đổi trong lúc tính:** khi lưu chỉ kiểm tra các POI đã dùng còn `Active`; không so snapshot hash và tính lại như API một ngày.
- `GET /trips/{id}` chỉ chủ chuyến (thành viên nhóm thuộc BE 4). Không chạy shadow scheduling cho chuyến.
- **Không chuyển mục nào** trong phạm vi BE 2 sang PR khác. Cờ phải tắt cho tới khi xong BE 3 và BE 4 (sửa một ngày hiện chưa loại điểm của ngày khác).

## Global Constraints

- Database-First; **không migration**. Phát hiện cần thì dừng và hỏi.
- `day_count` 2–4; giờ mỗi ngày 60–960 phút, mặc định 08:00–20:00, không qua ngày hôm sau; ngày đầu không ở quá khứ.
- Điểm khách chọn ≤ 6 × số ngày, ≤ 6 mỗi ngày; không POI nào ở hai ngày.
- Nơi ở (không bắt buộc) là POI `Active` thuộc `PlanningPoiEligibility.AccommodationPoiIds`, không bao giờ là điểm tham quan.
- Không giữ giao dịch database khi gọi AI, Mapbox hoặc chạy bộ xếp.
- `Trips:Enabled` tắt thì `POST /api/v1/trips` trả 404.
- API một ngày và client cũ trả kết quả như trước; chỉ thêm trường.
- `Result<T>` + `HandleFailure`. File `.cs` LF, không dòng trống cuối file.
- Commit cục bộ, không dòng ghi công. Push, PR, merge, đổi biến Railway: hỏi trước.

## Review Focus

1. Hai request cùng key đồng thời, hoặc hết hạn giữ chỗ giữa lúc tính: đúng một chuyến, bên mất chỗ không lưu (Task 7).
2. Ngân sách vừa đúng tiền điểm chọn: các ngày sau có phần chia bằng 0, không được ném lỗi `BudgetVnd <= 0` (Task 4).
3. Điểm chọn đóng cửa vào mọi ngày của chuyến: chuyến vẫn tạo, điểm vào "chưa xếp được", không nằm trong request ngày nào (Task 4, 6).
4. Nơi ở trùng điểm chọn, không phải lưu trú, hoặc `Inactive`: 422 rõ ràng, không lưu gì (Task 5, 7).
5. Thành viên nhóm chỉ thấy một ngày, gọi `groupTrips=true`: vẫn thấy đúng ngày đó, không thấy ngày khác (Task 9).

## File

| File (trong `src/`) | Việc |
| --- | --- |
| Create `TripMate.Domain/Entities/Trip.cs`, `Enums/TripStatus.cs`; modify `Entities/SchedulingRequest.cs` | Giữ chỗ của chuyến; `TripId`, `DayNo` |
| Create `TripMate.Infrastructure/Persistence/Configurations/TripConfiguration.cs`; modify `SchedulingRequestConfiguration.cs`, `ApplicationDbContext.cs`, `Common/Interfaces/IApplicationDbContext.cs` | Mapping |
| Create `TripMate.Application/Features/Scheduling/Common/DayPlanner.cs`; modify `Create/CreateSchedulingRequestCommandHandler.cs` | Xếp một ngày dùng chung |
| Create `Features/Trips/Create/*`, `Features/Trips/Planning/*`, `Features/Trips/GetDetail/*`, `Features/Trips/Common/*` | Tạo, chia ngày, đọc |
| Modify `Features/Itineraries/{List,GetDetail}/*`, `Common/{ItineraryDetailResponse,ItineraryDetailContext,ItineraryVersionService}.cs` | Trường mới, `groupTrips`, điểm về ngày cuối |
| Create `TripMate.Api/Controllers/V1/TripsController.cs`, `Requests/CreateTripRequest.cs`; modify `Common/ApiControllerBase.cs`, `appsettings.json` | API, cờ |
| Create `docs/UC-10-multi-day-trips-api-contract.md` | Hợp đồng cho Web, Mobile |

Test unit ở `tests/TripMate.Application.UnitTests/Features/Trips/`, test API và SQL ở `tests/TripMate.Api.IntegrationTests/Trips/`.

## Cách chạy test

```bash
docker compose up -d sqlserver   # đặt TRIPMATE_SQLSERVER_TEST_CONNECTION theo README.md, không in mật khẩu
dotnet test TripMate.slnx -c Release
dotnet format TripMate.slnx --verify-no-changes
```

Mỗi lần báo cáo ghi pass, fail, **skip**. Thiếu biến thì test SQL tự bỏ qua.

---

### Task 1: Entity và mapping

**Files:** 2 file Domain, 4 file mapping; test `Features/Trips/TripEntityTests.cs`, `Trips/TripMappingSqlServerTests.cs`.

**Interfaces (Produces):**

```csharp
public enum TripStatus { Processing, Completed, Failed }

// Trip : BaseEntity, cột theo database/migrations/20261213_uc10_multi_day_trips.sql
static Trip Reserve(long travelerUserId, Guid idempotencyKey, string requestHash, string? title, DateOnly startDate,
    int dayCount, string timeZoneId, long? lodgingPoiId, decimal? budgetVnd,
    IReadOnlyCollection<long> mandatoryPoiIds, Guid ownerId, DateTimeOffset leaseExpiresAtUtc,
    DateTimeOffset nowUtc);                                                             // đã giữ chỗ, attempt 1
void Claim(Guid ownerId, DateTimeOffset leaseExpiresAtUtc, DateTimeOffset nowUtc);      // chỉ khi hết hạn; tăng GenerationAttempt
void RenewLease(Guid ownerId, DateTimeOffset leaseExpiresAtUtc, DateTimeOffset nowUtc); // chủ còn hạn
void Complete(Guid ownerId, DateTimeOffset nowUtc);
void Fail(Guid ownerId, string failureCode, string failureMessage, DateTimeOffset nowUtc);
void Abandon(Guid ownerId, DateTimeOffset nowUtc);                                      // hạn = nowUtc, vẫn Processing

// SchedulingRequest
long? TripId; int? DayNo; Trip? Trip;
void AssignToTripDay(Trip trip, int dayNo);

// IApplicationDbContext (mặc định ném NotSupportedException như ItineraryPreTripChecks, để không phải sửa các fake)
DbSet<Trip> Trips { get; }
```

- [ ] **Step 0:** `dotnet build` + `dotnet test TripMate.slnx -c Release` trên nhánh sạch, ghi số pass/skip làm mốc.
- [ ] **Step 1: Test** `Claim_WhileLeaseIsActive_Throws`; `Claim_AfterAbandon_IncrementsAttempt`; `Complete_ClearsOwnerAndLease`; `RenewLease_ByAnotherOwner_Throws`; `Reserve_DayCountOutside2To4_Throws` (1, 5); `AssignToTripDay_DayBeyondDayCount_Throws`.
- [ ] **Step 2: Test SQL** `Trip_WithTwoDayRequests_RoundTrips`: lưu `Trip` đã `Complete` cùng hai request có `TripId`, `DayNo` 1 và 2; đọc lại đúng mọi cột (chứng minh mapping khớp schema và CHECK).
- [ ] **Step 3:** Chạy, mong đợi FAIL; viết entity và mapping; chạy, mong đợi PASS, `Skipped: 0`.
- [ ] **Step 4: Commit** `feat(trip): map multi-day trips and trip days`

### Task 2: Tách `DayPlanner` (không đổi hành vi)

**Interfaces (Produces):**

```csharp
internal static class DayPlanner
{
    internal sealed record Outcome(Result<GeneratedItineraryPlan> Plan, GenerationInput Input, bool IsOvertimeDraft);

    public static Task<Outcome> PlanAsync(
        GenerationInput input, bool allowShorterVisits, WeightedRequestInputs? weighted,
        IRouteDurationProvider routing, SchedulingGenerationOptions options, TimeOfDayOptions timeOfDayOptions,
        IReadOnlyCollection<PointOfInterest> traitPois,
        Func<GenerationInput, OvertimeDraft.Outcome, CancellationToken, Task<GeneratedItineraryPlan>> fillOvertime,
        CancellationToken cancellationToken);
}
```

Nội dung là đoạn rút ngắn → xếp → bản nháp vượt giờ → tinh chỉnh theo giờ trong `PrepareGenerationAsync`. Bắt lỗi phương tiện công cộng, shadow và funnel ở lại handler.

- [ ] **Step 1:** Di chuyển mã; handler gọi `DayPlanner` với `fillOvertime` là `FillOvertimeDraftAsync`.
- [ ] **Step 2:** `dotnet test -c Release --filter "FullyQualifiedName~Scheduling"` PASS, không file nào trong `Golden/` thay đổi.
- [ ] **Step 3: Commit** `refactor(trip): share single-day planning`

### Task 3: Command, validator, khung từng ngày, điểm về

**Interfaces (Produces):**

```csharp
public sealed record TripDayHours(TimeOnly? StartTime, TimeOnly? EndTime);   // mặc định 08:00, 20:00
public sealed record CreateTripCommand(long TravelerUserId, Guid IdempotencyKey, string? Title, DateOnly StartDate,
    IReadOnlyList<TripDayHours> Days, string TimeZoneId, decimal StartLatitude, decimal StartLongitude,
    string? StartLocationName, decimal ExplorationLatitude, decimal ExplorationLongitude, decimal SearchRadiusKm,
    long? EndPoiId, long? LodgingPoiId, TransportMode TransportMode, decimal? BudgetVnd,
    IReadOnlyList<long>? MandatoryPoiIds, RestPreference RestPreference,
    bool AllowShorterVisits = false, bool LunchBreak = false) : IRequest<Result<TripResponse>>;

internal sealed record TripDayFrame(int DayNo, DateOnly Date, DateTimeOffset StartAtUtc, int AvailableMinutes,
    RoutePoint Start, string? StartName, RoutePoint End, long? StoredEndPoiId, bool StoredReturnToStart);
internal static class TripDayLayout
{
    static IReadOnlyList<TripDayFrame> Build(CreateTripCommand command, TimeZoneInfo timeZone,
        PointOfInterest? lodging, PointOfInterest? endPoi);
}
internal static class TripDayEnd   // điểm về thật của một request: POI, điểm xuất phát chuyến (ngày cuối), hoặc điểm đi
{
    static Task<(RoutePoint Point, string? Name, string? Address)> ResolveAsync(IApplicationDbContext db, SchedulingRequest request, CancellationToken ct);
}
```

`TripResponse` khai báo ở Task 6; task này tạo record trước trong `Features/Trips/Common`.

- [ ] **Step 1: Test validator:** số ngày 1 và 5 bị từ chối; ngày 59 phút và 961 phút bị từ chối, 60 và 960 được; `EndTime <= StartTime` bị từ chối; giờ bắt đầu Ngày 1 đã qua theo múi giờ bị từ chối (kể cả hôm nay nhưng giờ đã qua), giờ chưa tới thì được; 13 điểm cho 2 ngày bị từ chối, 12 được; điểm trùng bị từ chối; tiêu đề > 200 ký tự bị từ chối; các luật tọa độ, bán kính, ngân sách, múi giờ giống `CreateSchedulingRequestCommandValidator`.
- [ ] **Step 2: Test `TripDayLayout` (theory 4 trường hợp):** có/không nơi ở × có/không điểm kết thúc. Kỳ vọng đúng bảng spec 5.1; 08:00 giờ Việt Nam = 01:00 UTC; ngày i là `StartDate + i - 1`.
- [ ] **Step 3: Test `TripDayEnd`:** ngày cuối của chuyến có nơi ở, `return_to_start` → điểm xuất phát của request Ngày 1; ngày giữa → điểm đi của chính nó; lịch đơn → như hiện nay.
- [ ] **Step 4:** Thay 4 chỗ đọc điểm về bằng `TripDayEnd`: `ItineraryDetailContext`/`ItineraryDetailResponse.EndLocation` và ba đoạn trong `ItineraryVersionService` (khoảng dòng 75, 433, 650). Test `GetDetail_LastTripDay_EndsAtTripStart`, `Adjust_LastTripDay_RoutesBackToTripStart`.
- [ ] **Step 5:** PASS. **Commit** `feat(trip): define trip input and day frames`

### Task 4: Chia điểm, chia gợi ý, chia ngân sách (hàm thuần)

**Interfaces (Produces, `Features/Trips/Planning`):**

```csharp
internal static class ChosenPlaceSplitter
{
    // dayNo -> điểm chọn; điểm đóng cửa mọi ngày không có trong kết quả
    static IReadOnlyDictionary<int, IReadOnlyList<long>> Split(IReadOnlyList<TripDayFrame> days, IReadOnlyList<GenerationCandidate> chosen);
    // tryFit trả giờ kết thúc nếu xếp được trong giờ ngày đó, null nếu không
    static Task<IReadOnlyDictionary<int, IReadOnlyList<long>>> RebalanceAsync(
        IReadOnlyDictionary<int, IReadOnlyList<long>> split, IReadOnlyList<TripDayFrame> days,
        IReadOnlyList<GenerationCandidate> chosen,
        Func<int, IReadOnlyList<long>, CancellationToken, Task<DateTimeOffset?>> tryFit, CancellationToken ct);
}
internal static class SuggestionSplitter
{
    static IReadOnlyDictionary<int, IReadOnlyList<long>> Split(IReadOnlyList<TripDayFrame> days,
        IReadOnlyDictionary<int, IReadOnlyList<long>> chosenByDay, IReadOnlyList<GenerationCandidate> chosen,
        IReadOnlyList<GenerationCandidate> rankedSuggestions, int maxCandidatesPerDay);
}
internal static class TripDayBudget
{
    static decimal? For(decimal? tripBudget, decimal spent, IReadOnlyList<decimal> chosenCostFromThisDayOn);
}
```

Thuật toán:
- `Split`: số điểm mỗi ngày tối đa `ceil(n / số ngày)`, nới tới 6 khi thứ trong tuần buộc phải vậy. Tâm cụm ban đầu lấy bằng farthest-point (đường chim bay); điểm ít ngày mở cửa nhất xếp trước; vào ngày mở cửa có tâm gần nhất; hòa thì ngày nhỏ hơn. So thứ như `ItineraryScheduleEvaluator` (`(byte)date.DayOfWeek`).
- `RebalanceAsync`: với ngày không fit, thử từng điểm (điểm mà bỏ nó đi thì về sớm nhất trước) sang ngày mở cửa, dưới 6 điểm, gần nhất, và **vẫn fit sau khi nhận**. Không điểm nào chuyển được thì giữ nguyên.
- `SuggestionSplitter`: trước hết mỗi ngày không có điểm chọn lấy một điểm mở cửa hôm đó (theo thứ tự xếp hạng); sau đó theo thứ tự xếp hạng, mỗi điểm vào ngày mở cửa có tâm gần nhất và còn dưới `ceil(pool / số ngày)`, không thì ngày còn chỗ ít điểm nhất. Ngày không có điểm chọn lấy tâm farthest-point từ pool.
- `For`: `chosenCost[0] + max(0, budget − spent − tổng chosenCost) / số ngày còn lại`, làm tròn xuống 2 chữ số, tối thiểu 0,01.

- [ ] **Step 1: Test:**
  - `Split_TwoFarClusters_PutsEachClusterOnItsOwnDay`; `Split_SevenNearbyPlacesTwoDays_Gives4And3`
  - `Split_PlaceOpenOnlyOnDay2Weekday_GoesToDay2`; `Split_PlaceClosedEveryTripDay_IsOmitted`
  - `Rebalance_OverfullDay_MovesAPlaceToADayWithRoom`; `Rebalance_NoDayAccepts_KeepsOriginalSplit`; `Rebalance_NeverExceedsSix`
  - `Suggestions_NeverShareAPlace_AndRespectDayCapacity` (≤ `maxCandidatesPerDay - chosen`); `Suggestions_SkipDaysWherePlaceIsClosed`; `Suggestions_EveryDayGetsSomePlace`; `Suggestions_SmallPool_GivesEveryEmptyDayAnOpenPlaceFirst`
  - `Budget_SplitsRemainderEvenly` (900.000, chi 0, chosen [300.000, 0, 0] → 500.000); `Budget_ExactlyConsumed_ReturnsMinimum` (→ 0,01); `Budget_Null_ReturnsNull`
- [ ] **Step 2:** FAIL, viết, PASS. **Commit** `feat(trip): split places and budget across days`

### Task 5: `TripPlanner` (pha "tính")

**Interfaces:**
- Consumes: `DayPlanner`, `TripDayLayout`, ba hàm của Task 4, `PoiRankingOrchestrator`, `EffectiveSchedulingSettings`, `MatrixCandidateSelector`, `SpareTimeFill.FillAsync`.
- Produces:

```csharp
internal sealed record TripDayPlan(TripDayFrame Frame, IReadOnlyList<long> ChosenIds, decimal? BudgetVnd, GeneratedItineraryPlan Plan);
internal sealed record TripPlan(IReadOnlyList<TripDayPlan> Days, IReadOnlyCollection<string> PreferenceTokens,
    IReadOnlyDictionary<long, ExplanationPoiMetadata> PoiMetadata);
internal sealed class TripPlanner
{
    // Failure mang metadata ["dayNo"] khi lỗi thuộc một ngày
    Task<Result<TripPlan>> PlanAsync(CreateTripCommand command, Func<CancellationToken, Task<bool>> renewLease, CancellationToken ct);
}
```

Trình tự: tải ứng viên một lần (`WithPlanningDetails`, thêm nơi ở và điểm kết thúc) → kiểm tra điểm chọn và nơi ở → ngân sách (điểm chọn thiếu giá hoặc tổng vượt ngân sách → `ConstraintsInfeasible`) → xếp hạng **một lần** → `Split` → `Rebalance` (bảng nhỏ mỗi ngày, `ForTrialRuns`) → `SuggestionSplitter` (`min(23, EffectiveMaxMatrixCandidates)`) → mỗi ngày: gia hạn, lấy một bảng, bọc `SubsetRouteDurationProvider`, gọi `DayPlanner`. `TripErrorCodes`: `trip.not_found`, `trip.access_denied`, `trip.lodging_unavailable`.

- [ ] **Step 1: Test** (route provider giả ghi lại số điểm mỗi lần gọi):
  - `FourDays_UsesAtMost3000Elements_AndAtMost25PointsPerCall`
  - `FourDays_NoPoiAppearsTwice_AndEveryChosenPlaceIsScheduledOrUnplaced`
  - `Ranking_IsCalledOnce`
  - `DayTooShortForItsPlaces_MovesThemToARoomierDay`
  - `NoDayHoldsThePlaces_GivesOvertimeDraft`
  - `ChosenPlaceClosedAllDays_IsUnplaced_AndNotMandatoryOnAnyDay`
  - `NotEnoughPlacesForEveryDay_FailsWithDayNo`
  - `LodgingNotAccommodation_Fails` / `LodgingAlsoChosen_Fails` / `LodgingInactive_Fails` → `trip.lodging_unavailable` hoặc thông báo lưu trú hiện có
  - `BudgetBelowChosenCost_Fails`
  - `LeaseLostBeforeDay2_Stops` (renewLease trả false → không gọi routing nữa)
- [ ] **Step 2:** FAIL, viết, PASS. **Commit** `feat(trip): plan every day of a trip`

### Task 6: Đọc chuyến

**Interfaces (Produces):**

```csharp
public sealed record TripResponse(long TripId, string? Title, DateOnly StartDate, int DayCount, string TimeZoneId,
    decimal? BudgetVnd, TripPlaceDto? Lodging, IReadOnlyList<TripDayDto> Days, IReadOnlyList<TripPlaceDto> UnplacedPlaces);
public sealed record TripPlaceDto(long PoiId, string Name);
public sealed record TripDayDto(int DayNo, DateOnly Date, long ItineraryId, long SchedulingRequestId, string Status,
    DateTimeOffset? ValidFrom, DateTimeOffset? ValidTo, int LateMinutes, decimal TotalEstimatedCost, int StopCount);
public sealed record GetTripQuery(long TripId, long TravelerUserId) : IRequest<Result<TripResponse>>;
```

Lịch hiện hành của một ngày = version lớn nhất của request. `Status` là `Completed` khi lộ trình đã đi hết (như `GetItineraryDetail`). `LateMinutes` dùng `ItineraryOverflowDto.From`. `UnplacedPlaces` = `Trips.mandatory_poi_ids_json` trừ điểm tham quan của mọi ngày.

- [ ] **Step 1: Test:** `Get_ReturnsDaysInOrder_WithCurrentVersion`; `Get_UnplacedIsMandatoryMinusVisitsOfAllDays`; `Get_ProcessingOrFailedTrip_ReturnsNotFound` (theory); `Get_OtherTraveler_ReturnsAccessDenied`; `Get_FinishedDay_ReportsCompleted`.
- [ ] **Step 2:** FAIL, viết, PASS. **Commit** `feat(trip): read a trip`

### Task 7: Tạo chuyến (ba pha)

**Interfaces:**
- Consumes: `TripPlanner`, entity Task 1, `ISchedulingRequestLock`, `IGenerateRateLimiter`, `GetTripQuery` (dựng response và replay).
- Produces: `CreateTripCommandHandler`; `internal static Guid DayKey(Guid tripKey, int dayNo)` = 16 byte đầu của SHA-256(`tripKey bytes || (byte)dayNo`).

1. Giữ chỗ (giao dịch ngắn, khóa như API một ngày): khác hash → `IdempotencyKeyPayloadMismatch`; `Completed`/`Failed` → trả lại; `Processing` còn hạn → chờ; còn lại → `Claim`. Rate limit sau khi giữ chỗ mới; bị từ chối thì xóa bản ghi vừa tạo (nhận lại chỗ thì `Abandon`).
2. `TripPlanner.PlanAsync` ngoài giao dịch.
3. Lưu (một giao dịch): còn giữ chỗ và POI đã dùng còn `Active`; mỗi ngày một request (`DayKey`, hash = SHA-256 của hash chuyến + số ngày, `Claim` + `CompleteGeneration`), `Itinerary.CreateCspGenerated`, item kèm câu mẫu, `RecordMandatoryAsync`; `Trip.Complete`. Sau commit mới đưa vào hàng chờ giải thích.

Lỗi không xếp được → `Trip.Fail` (thông báo "Day n: …"), metadata `dayNo`. Lỗi routing, hết thời gian, hủy, ngoại lệ → `Abandon`.

- [ ] **Step 1: Test unit (EF InMemory):**
  - `Create_SavesTripAndOneRequestAndItineraryPerDay`
  - `Create_SameKeyAgain_ReturnsSameTrip_WithoutRoutingCalls`
  - `Create_SameKeyOtherBody_ReturnsPayloadMismatch`
  - `Create_InfeasibleDay_LeavesOnlyFailedTrip_AndReplaysTheSameError`
  - `Create_RoutingFailure_CanBeRetriedWithSameKey`
  - `Create_RateLimited_LeavesNoRow`; `Create_CountsAsOneGeneration` (limiter gọi đúng 1 lần)
  - `Create_LeaseTakenByAnotherOwner_DoesNotSave`
  - `Create_PlanningRunsOutsideTransactions`
  - `DayKey_IsStableAndDiffersByDay`
- [ ] **Step 2: Test SQL:** `Create_TwoConcurrentRequestsSameKey_MakeOneTripAndOneSetOfMapboxCalls` (tiêu chí 4); `Create_SaveFailsOnDay2_SavesNoDay` (interceptor ném lỗi → 0 request, 0 itinerary).
- [ ] **Step 3:** FAIL, viết, PASS, `Skipped: 0`. **Commit** `feat(trip): create a multi-day trip`

### Task 8: API và cờ

**Interfaces (Produces):** `TripOptions { const string SectionName = "Trips"; bool Enabled }`; `TripsController` (`[Authorize(Roles = Traveler)]`, `api/v1/trips`): `POST` (header `Idempotency-Key`, 201 `TripResponse`), `GET {tripId:long}`. `HandleFailure`: `trip.not_found` 404, `trip.access_denied` 403, `trip.lodging_unavailable` 422; mã `planning.*` đã có ánh xạ. `appsettings.json`: `"Trips": { "Enabled": false }`. Log một dòng khi tạo xong: `Trip generation: days={Days} rankingMs={..} planMs={..} saveMs={..} totalMs={..}`.

- [ ] **Step 1: Test:** `Post_WhenFlagOff_Returns404_AndSavesNothing`; `Post_WhenFlagOn_Returns201WithDays`; `Post_WithoutIdempotencyKey_Returns400`; `Post_Unauthenticated_Returns401`; `Post_DefaultHoursAre0800To2000`; `Get_WhenFlagOff_StillReadsExistingTrip`; `Get_FailedTrip_Returns404`; OpenAPI có hai endpoint.
- [ ] **Step 2:** FAIL, viết, PASS. **Commit** `feat(api): expose multi-day trips behind a flag`

### Task 9: `tripId`, `dayNo`, `dayCount`, `groupTrips`

**Interfaces (Produces):** `ItinerarySummaryResponse` và `ItineraryDetailResponse` thêm `long? TripId = null, int? DayNo = null, int? DayCount = null` ở cuối; `ListMyItinerariesQuery(..., bool GroupTrips = false)`.

`groupTrips=true`: trạng thái gộp tính từ trạng thái hiệu lực của mọi ngày được xem (ngày đã đi hết = `Completed`); tiêu đề là `Trips.title` nếu có. Đọc các chuyến trong tập lịch người dùng được xem, chọn một request đại diện mỗi chuyến (Q5) **trong tập được xem**, lọc bỏ request còn lại trước khi đếm và phân trang.

- [ ] **Step 1: Test:** `Detail_TripDay_HasTripFields` / `Detail_SingleDay_HasNulls`; `List_WithoutGroupTrips_ReturnsEveryDay` (như trước); `List_GroupTrips_ReturnsOneRowPerTrip_AndTotalCountMatches`; theory chọn ngày đại diện (trước, trong, sau chuyến, đang dẫn đường); theory trạng thái gộp; `List_GroupTrips_FinishedTrip_IsCompleted`; `List_GroupTrips_PrefersTripTitle`; `List_GroupTrips_MemberSeesOnlyTheirDay`; `List_GroupTrips_PagesAcrossTripsAndSingleDays`.
- [ ] **Step 2:** FAIL, viết, PASS. **Commit** `feat(trip): group trip days in the itinerary list`

### Task 10: Tài liệu, kiểm tra, bàn giao

- [ ] `docs/UC-10-multi-day-trips-api-contract.md`: body, response, mã lỗi, `groupTrips`, mốc chờ cho Mobile, mức sàn ngân sách ngày 0,01 (ngân sách đã dùng hết thì ngày sau chỉ nhận điểm miễn phí).
- [ ] `dotnet build` 0 warning mới; `dotnet test TripMate.slnx -c Release` 0 fail (so với mốc Task 1); `dotnet format --verify-no-changes`; `git diff origin/develop --stat` không có file trong `database/`.
- [ ] Viết kịch bản UAT (Antigravity chạy) trong `Handoff/`, gồm đo thời gian bên dưới.
- [ ] Cập nhật `Handoff/UC-10-tien-do-va-cau-hoi-2026-12-12(new).md` mục 1 và 5.
- [ ] Review cả nhánh, sửa Critical/High, báo kết quả. Chờ đồng ý mới push và mở PR.

## Đo thời gian tạo chuyến 4 ngày (Mobile bỏ chờ sau 30 giây)

Ước lượng trần: xếp hạng ≤ 5 giây + 4 ngày × (một bảng Mapbox + CSP ≤ 2,5 giây) + lưu; thường dưới 20 giây nhưng phải đo thật vì Mapbox và máy Railway khác máy dev.

Sau khi merge và Railway deploy (**cần bạn đồng ý**): bật `Trips__Enabled=true` (client chưa gọi API này), dùng `tr05` tạo chuyến 4 ngày ba lần (không điểm chọn; 12 điểm có nơi ở; 24 điểm), đọc `totalMs` trong dòng log `Trip generation` và cộng các dòng `Mapbox matrix call`, rồi tắt cờ. Trên 20 giây thì PR Mobile nâng `receiveTimeout` riêng cho `POST /trips`; trên 30 giây thì báo bạn trước khi làm Web, Mobile.
