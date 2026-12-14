# UC-10 BE 3: sửa một ngày của chuyến không lặp điểm, chấp nhận cả chuyến

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Sau khi tạo chuyến, mọi thao tác trên một ngày (sửa, tạo lại, gợi ý, đổi lộ trình) không lấy điểm của ngày khác; chấp nhận một ngày là chấp nhận cả chuyến.

**Architecture:** Một nơi duy nhất (`TripDayPlaces`) trả lời "ngày khác đang dùng điểm nào"; `ItineraryVersionService`, gợi ý và đổi lộ trình đều hỏi nơi này. Mọi thao tác ghi lịch của một ngày lấy chung một khóa mức chuyến, nên kiểm tra trùng điểm nằm trong khóa.

**Tech Stack:** .NET 10, MediatR, EF Core Database-First, SQL Server `sp_getapplock`, xUnit + FluentAssertions.

**Spec:** `specs/UC-10-multi-day-trips-spec.md` (đã duyệt 13/12), mục 5.3, 9, 10.

**Nhánh:** `feature/uc10-multi-day-trips-edit-accept` (worktree `_wt/Capstone_BE_trips3`), tách từ `3423777f` của BE 2 (PR #327 chưa merge).

## Global Constraints

- Không có migration, không thêm endpoint: toàn bộ schema đã có từ PR 1.
- Lịch một ngày (`SchedulingRequest.TripId == null`) giữ nguyên hành vi.
- Hành vi mới đi theo dữ liệu (`TripId`), không phụ thuộc cờ `Trips__Enabled`.
- Mã lỗi mới: `trip.place_used_on_another_day` (HTTP 422), ProblemDetails có `poiId` và `dayNo`.
- Chuỗi lỗi bằng tiếng Anh như các lỗi lịch hiện có; client dịch theo mã.
- File `.cs` xuống dòng LF, không có newline cuối; không chuỗi ma thuật; không `AsNoTracking` cho thực thể sẽ sửa.
- Commit sau mỗi task, không attribution. Không push, không mở PR khi chưa được đồng ý.
- Không commit 5 file Golden JSON bị test sửa (`git checkout -- tests/TripMate.Application.UnitTests/Features/Scheduling/Golden`).

## Quyết định của kế hoạch (spec không ghi, duyệt cùng kế hoạch)

| # | Quyết định |
| --- | --- |
| D1 | "Đang dùng ở ngày khác" = mọi item có điểm (cả điểm nghỉ) trong **bản hiện hành** của ngày khác. Ngày có bản hiện hành `Cancelled` không tính. |
| D2 | Khi sửa, chỉ từ chối điểm **mới thêm** vào ngày đó. Điểm đã có sẵn trong ngày (kể cả lỡ trùng) vẫn sắp xếp và xóa được. |
| D3 | Gợi ý tự động của ngày khác bỏ qua điểm kết thúc của chuyến (như lúc tạo). Khách tự chọn điểm đó thì vẫn được. |
| D4 | Đề xuất đổi lộ trình tạo trước khi ngày khác lấy mất điểm thay thế: khi chấp nhận thì đề xuất hết hiệu lực với lỗi `ProposalInfeasible` sẵn có, không dùng mã mới. |
| D5 | Đổi lộ trình bỏ một điểm không bắt buộc thì không sửa `Trips.mandatory_poi_ids_json`; điểm khách chọn khi đó hiện là "chưa xếp được". Chỉ việc khách tự sửa mới cập nhật danh sách. |

**Đã chốt khi duyệt (14/12):** duyệt D1–D5. Điểm bỏ qua (Skipped) ở một ngày đã xong vẫn tính là đang dùng, ngày khác bị **chặn**. Làm lần lượt Task 1 → 8 trong một phiên, cuối nhánh một reviewer độc lập.

## Review Focus

1. Điểm khách **bỏ qua khi đi** ở một ngày đã xong rồi muốn thêm vào ngày sau: bị từ chối, vì điểm vẫn nằm trong lịch ngày đó (theo đúng chữ spec; xem câu hỏi cuối).
2. Mọi điểm quanh đó đều đã thuộc ngày khác: tạo lại trả `itinerary.no_alternative`, không lưu lịch rỗng (test ở Task 2).
3. Gửi lại cùng `Idempotency-Key` sau khi ngày khác đã lấy điểm đó: vẫn trả kết quả cũ, không báo trùng (test ở Task 4).
4. Chấp nhận ngày đã `Cancelled`: lỗi, và ngày anh em còn Draft **không** bị đổi (test ở Task 7).
5. Hai ngày cùng thêm một điểm cùng lúc: đúng một bên thành công, không deadlock (test SQL ở Task 8).

---

### Task 1: Khóa chung mức chuyến

**Files:**
- Modify: `src/TripMate.Application/Features/Itineraries/Common/{ItineraryMutationLockResource,IItineraryMutationLock}.cs`
- Modify: `src/TripMate.Infrastructure/Persistence/SqlServerItineraryMutationLock.cs`
- Modify: các handler `Itineraries/{Accept,AdjustItems,Regenerate}`, `Rerouting/{Accept,Reject}`
- Modify (lớp giả trong test): `TripMateApiFactory.cs`, `ItineraryMutationEndpointTests.cs`, `ItineraryMutationSqlServerTests.cs`, `ItineraryVersionServiceTests.cs`, `ItineraryVersionServiceDraftOverflowTests.cs`, hai file test `*ReroutingProposalCommandHandlerTests.cs`
- Test: `tests/TripMate.Application.UnitTests/Features/Trips/TripDayEditTests.cs` (mới), `.../Trips/TripDays.cs` (mới, helper)

**Interfaces:**
- Produces:
  - `record ItineraryMutationResource(long Id, long? TripId)`; `ResolveAsync(db, itineraryId, ct)` trả `Result<ItineraryMutationResource>`
  - `Task IItineraryMutationLock.AcquireTripAsync(long tripId, CancellationToken ct)`; SQL resource `TripMate:TripMutation:{tripId}`
  - extension `AcquireForAsync(this IItineraryMutationLock, ItineraryMutationResource, CancellationToken)`: có `TripId` thì khóa chuyến, không thì khóa như cũ
  - helper test `TripDays.CreateAsync(CreateTripCommandHandlerTests.Harness harness, CreateTripCommand command)` trả `TripDay[]` (`DayNo, TripId, ItineraryId, RequestId, VisitIds`), tạo chuyến bằng handler thật; `TripDays.CurrentAsync(TestDbContext db, long requestId)` trả bản hiện hành kèm items

- [ ] **Step 1: Viết test hỏng**

```csharp
[Fact]
public async Task Resolve_ForADayOfATrip_ReturnsTheTrip()
{
    await using var harness = new CreateTripCommandHandlerTests.Harness();
    await harness.SeedAsync(4);
    var days = await TripDays.CreateAsync(harness, TripTestData.Command());

    var first = await ItineraryMutationLockResource.ResolveAsync(harness.DbContext, days[0].ItineraryId, default);
    var second = await ItineraryMutationLockResource.ResolveAsync(harness.DbContext, days[1].ItineraryId, default);

    first.Value.TripId.Should().Be(days[0].TripId);
    second.Value.TripId.Should().Be(days[0].TripId);
}
```

Thêm `Regenerate_OfATripDay_TakesTheTripLock` (lock giả ghi lại: `TripLocks` bằng `[tripId]`, `DayLocks` rỗng). Test `Regenerate_UsesSchedulingRequestAsTheMutationLockResource` sẵn có giữ nguyên nghĩa cho lịch đơn.

- [ ] **Step 2:** `dotnet test tests/TripMate.Application.UnitTests -c Release --filter "FullyQualifiedName~TripDayEditTests"` → lỗi biên dịch `TripId` chưa có.
- [ ] **Step 3:** Cài đặt. `ResolveAsync` đọc `SchedulingRequestId`, `SchedulingRequest.TripId` trong một truy vấn; lịch đơn giữ `Id = SchedulingRequestId ?? Id`.
- [ ] **Step 4:** Chạy lại filter trên, rồi `--filter "FullyQualifiedName~Itineraries|FullyQualifiedName~Rerouting"` → PASS.
- [ ] **Step 5:** Commit `feat(trip): lock the whole trip when one of its days is changed`.

### Task 2: `TripDayPlaces` và tạo lại một ngày

**Files:**
- Create: `src/TripMate.Application/Features/Trips/Common/TripDayPlaces.cs`
- Modify: `ItineraryVersionService.CreateRegeneratedVersionAsync`
- Test: `TripDayEditTests.cs`

**Interfaces:**
- Produces:
  - `TripDayPlaces.UsedOnOtherDaysAsync(IApplicationDbContext, SchedulingRequest, CancellationToken)` → `IReadOnlyDictionary<long, int>` (poiId → số ngày nhỏ nhất đang dùng; rỗng cho lịch đơn)
  - `TripDayPlaces.ReservedAsync(...)` → `IReadOnlySet<long>` = các khóa ở trên cộng điểm kết thúc chuyến khi request không phải ngày cuối (D3)
  - Bảng `Trips` không có cột điểm kết thúc: đọc `EndPointOfInterestId` của request ngày cuối (`DayNo == trip.DayCount`). **Không** đọc của Ngày 1, vì đó là nơi ở khi chuyến có nơi ở.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Fact]
public async Task Regenerate_ADay_NeverTakesAPlaceOfAnotherDay()
{
    // 4 places; the other day's places were never suggested to day 1, so today they rank first.
    result.IsSuccess.Should().BeTrue();
    VisitIds(result.Value).Should().NotIntersectWith(days[1].VisitIds);
}
```

Cùng kiểu:
- `Regenerate_WhenOnlyOtherDaysPlacesRemain_KeepsTheDay`: 2 điểm, mỗi ngày một; `result.ErrorCode == ItineraryErrorCodes.NoAlternative`.
- `Regenerate_MayReuseThePlaceOfACancelledDay`: đặt `Status` ngày 2 = `Itinerary.CancelledStatus` qua `db.Entry`; tạo lại ngày 1 thành công và chứa điểm của ngày 2.
- `Regenerate_DayOne_DoesNotSuggestTheTripEndPlace`: `command with { EndPoiId = endId }`; `VisitIds(result.Value).Should().NotContain(endId)`.

- [ ] **Step 2:** Chạy filter `TripDayEditTests` → FAIL (ngày 1 lấy điểm ngày 2).
- [ ] **Step 3:** Cài đặt. Bản hiện hành mỗi ngày: `Version` lớn nhất rồi `Id` lớn nhất theo `SchedulingRequestId` (như `GetTripQueryHandler`). Lọc `eligiblePois` trước `LimitMatrixCandidates`: giữ điểm bắt buộc của ngày, bỏ điểm thuộc `ReservedAsync`.
- [ ] **Step 4:** Chạy lại → PASS.
- [ ] **Step 5:** Commit `feat(trip): regenerate a day without taking another day's places`.

### Task 3: Điểm nghỉ và gợi ý lấp giờ trống

**Files:**
- Modify: `ItineraryVersionService.BuildEvaluationContextAsync`, `.SuggestSpareTimeFillAsync`
- Test: `TripDayEditTests.cs`

**Interfaces:**
- Consumes: `TripDayPlaces.ReservedAsync`.
- Produces: `EvaluateStopVariantsAsync` không bao giờ tự chèn điểm của ngày khác; điểm trong `variants` vẫn được giữ.

- [ ] **Step 1: Viết test hỏng**
  - `FillSuggestions_ForATripDay_SkipPlacesOfOtherDays`: `SuggestSpareTimeFillAsync` cho ngày 1 còn nhiều giờ trống; `Candidates.Select(c => c.Poi.Id).Should().NotIntersectWith(days[1].VisitIds).And.NotBeEmpty()` (seed 6 điểm để còn điểm tự do).
  - `Evaluate_ATripDay_DoesNotRestAtAPlaceOfAnotherDay`: seed một điểm danh mục `Rest area`, khách chọn và nằm ở ngày 2; chuyến `RestPreference.Frequent`; đánh giá ngày 1 với stay 180 phút; `Plan.Items.Select(i => i.PointOfInterestId).Should().NotContain(restAreaId)`. Nếu splitter xếp điểm nghỉ vào ngày 1 thì đánh giá ngày còn lại.
- [ ] **Step 2:** Chạy → FAIL.
- [ ] **Step 3:** Cài đặt: context lọc `keepIds.Contains(id) || !reserved.Contains(id)` trước giới hạn matrix; fill thêm `reserved` vào `excluded`.
- [ ] **Step 4:** Chạy `TripDayEditTests` và `--filter "FullyQualifiedName~Itineraries"` → PASS.
- [ ] **Step 5:** Commit `feat(trip): keep other days' places out of rest stops and fill suggestions`.

### Task 4: Sửa điểm: từ chối điểm trùng, cập nhật điểm khách chọn

**Files:**
- Modify: `AdjustItineraryItemsCommandHandler.cs`, `TripErrorCodes.cs`, `src/TripMate.Domain/Entities/Trip.cs`, `src/TripMate.Api/Common/ApiControllerBase.cs`
- Test: `TripDayEditTests.cs`, `TripEntityTests.cs`

**Interfaces:**
- Consumes: `TripDayPlaces.UsedOnOtherDaysAsync`.
- Produces: `TripErrorCodes.PlaceUsedOnAnotherDay = "trip.place_used_on_another_day"`; `void Trip.ForgetChosenPlaces(IEnumerable<long> removedPoiIds)`.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Fact]
public async Task Adjust_AddingAPlaceOfAnotherDay_IsRejectedAndNamesTheDay()
{
    result.ErrorCode.Should().Be(TripErrorCodes.PlaceUsedOnAnotherDay);
    result.ErrorMetadata["poiId"].Should().Be(days[1].VisitIds[0]);
    result.ErrorMetadata["dayNo"].Should().Be(2);
    result.ErrorMessage.Should().Be("This place is already on Day 2 of this trip.");
    // nothing saved: day 1 is still version 1
}
```

Cùng kiểu:
- `Adjust_ADayThatAlreadyHoldsADuplicate_CanStillBeReordered` (D2: chèn tay item trùng vào DB).
- `Adjust_RemovingAChosenPlace_DropsItFromTheTrip`: `trip.MandatoryPoiIdsJson` không còn id đó, và `GetTripQueryHandler` không liệt kê nó trong `UnplacedPlaces`.
- `Adjust_Failing_KeepsTheChosenPlacesOfTheTrip` (yêu cầu sửa bị từ chối thì danh sách không đổi).
- `Adjust_ReplayedKey_ReturnsTheSavedVersion_EvenAfterAnotherDayTookThePlace`.
- `TripEntityTests`: `ForgetChosenPlaces` chỉ bỏ đúng id, id lạ thì không đổi.

- [ ] **Step 2:** Chạy → FAIL.
- [ ] **Step 3:** Cài đặt. Kiểm tra đặt **sau** nhánh replay idempotency và `RequireCurrentVersion`, trước `KeepOnlyMandatoryPois`. Thêm mapping 422.
  - `ResolveCurrentAsync` không nạp `Items`: phải truy vấn riêng `currentVisitIds` từ `dbContext`. "Mới thêm" = stop không nằm trong đó.
  - Nhiều điểm mới bị trùng: duyệt theo thứ tự `command.EffectiveStops`, lỗi mang `poiId` và `dayNo` của điểm trùng đầu tiên.
  - Đọc `dayMandatoryIds` từ `MandatoryPoiIdsJson` **trước** `KeepOnlyMandatoryPois`. Điểm bị xóa = (`currentVisitIds` ∪ `dayMandatoryIds`) − stops.
  - Chỉ gọi `trip.ForgetChosenPlaces` **sau** khi `CreateAdjustedVersionAsync` thành công; `Trip` được track và lưu cùng `SaveChangesAsync` của bản mới.
  - Test thêm: `Adjust_AddingTwoPlacesOfOtherDays_ReportsTheFirstInTheSentOrder`.
- [ ] **Step 4:** Chạy `TripDayEditTests`, `TripEntityTests` → PASS.
- [ ] **Step 5:** Commit `feat(trip): reject a place another day holds and forget removed chosen places`.

### Task 5: Gợi ý ăn uống, thay thế, trong nhà

**Files:**
- Modify: `GetItinerarySuggestionsQueryHandler.LoadPlacesAsync`
- Test: `TripDayEditTests.cs`

**Interfaces:**
- Consumes: `TripDayPlaces.ReservedAsync`.

- [ ] **Step 1:** `[Theory]` `Suggestions_ForATripDay_SkipPlacesOfOtherDays` cho `KindReplace`, `KindFood` (quán ăn do ngày 2 giữ) và `indoorOnly: true`: `Items.Select(i => i.PoiId).Should().NotIntersectWith(days[1].VisitIds)`, và còn ít nhất một gợi ý tự do.
- [ ] **Step 2:** Chạy → FAIL.
- [ ] **Step 3:** Lọc trong `FilterReady`, để nhánh "không còn cùng danh mục" vẫn rơi xuống danh mục khác.
- [ ] **Step 4:** Chạy `TripDayEditTests` và `GetItinerarySuggestionsQueryHandlerTests` → PASS.
- [ ] **Step 5:** Commit `feat(trip): leave other days' places out of suggestions`.

### Task 6: Đổi lộ trình

**Files:**
- Modify: `Rerouting/Engine/ReroutingProposalBuilder.cs`, `Rerouting/Accept/AcceptReroutingProposalCommandHandler.cs`
- Test: `tests/TripMate.Application.UnitTests/Features/Rerouting/TripDayReroutingTests.cs` (mới, dùng `ReroutingTestKit`; thêm vào kit cách gắn request vào một chuyến hai ngày)

**Interfaces:**
- Consumes: `TripDayPlaces.ReservedAsync`, `UsedOnOtherDaysAsync`.

- [ ] **Step 1:**
  - `Proposal_ForATripDay_DoesNotReplaceWithAPlaceOfAnotherDay`: kịch bản `POIClosure` có hai điểm thay thế, điểm gần hơn thuộc ngày 2 → đề xuất dùng điểm kia.
  - `Accept_WhenAnotherDayTookTheReplacementSinceTheProposal_ExpiresTheProposal`: `result.ErrorCode == ReroutingErrorCodes.ProposalInfeasible`, proposal `Expired`, không có bản mới.
- [ ] **Step 2:** Chạy → FAIL.
- [ ] **Step 3:** Builder thêm `ReservedAsync` vào `excluded`. Accept, trong khóa: kiểm tra đặt **sau** bước đổi phiên bản / đổi `BaseStops` và **trước** `EvaluateAsync` (đề xuất cũ vẫn trả `ProposalExpired`, không gọi Mapbox thừa). Stop đề xuất không có trong `BaseStops` mà nằm trong `UsedOnOtherDaysAsync` → `ExpireAsync(... Infeasible)`.
- [ ] **Step 4:** Chạy `--filter "FullyQualifiedName~Rerouting"` → PASS.
- [ ] **Step 5:** Commit `feat(trip): reroute a day without taking another day's places`.

### Task 7: Chấp nhận cả chuyến

**Files:**
- Modify: `AcceptItineraryCommandHandler.cs`
- Test: `TripDayEditTests.cs`

- [ ] **Step 1: Viết test hỏng**

```csharp
[Fact]
public async Task Accept_OneDay_AcceptsEveryDraftDayOfTheTrip()
{
    // 3 days, accept day 2
    result.Value.ItineraryId.Should().Be(days[1].ItineraryId);
    (await StatusesAsync(harness, days)).Should().AllBe(Itinerary.ActiveStatus);
}
```

Cùng kiểu:
- `Accept_AnAlreadyActiveDay_StillAcceptsTheDraftDays`.
- `Accept_SkipsCompletedAndCancelledSiblings_WithoutError` (nghiệm thu 8): ngày 1 `Completed`, ngày 3 `Cancelled`, chấp nhận ngày 2 → thành công, hai ngày kia giữ nguyên.
- `Accept_ACancelledDay_FailsAndChangesNoDay`: `ErrorCode == ItineraryErrorCodes.InvalidState`, ngày khác vẫn `Draft`.
- `Accept_OnlyAcceptsTheCurrentVersionOfEachSibling`: bản cũ của ngày anh em vẫn `Draft`.
- `Accept_ADayAlreadyWalked_FailsAndChangesNoDay`: ngày được gọi có `TripSession` với `CompletionReason == RouteFinished` (status trong DB vẫn `Active`), ngày anh em còn `Draft` → `InvalidState`, không ngày nào đổi.

- [ ] **Step 2:** Chạy → FAIL.
- [ ] **Step 3:** Với ngày thuộc chuyến: trước `Accept`, nếu `ItineraryNavigationLock.IsRouteFinishedAsync` đúng thì trả `InvalidState`. Lịch một ngày giữ nguyên hành vi. Sau `Accept` của ngày được gọi (lỗi thì trả ngay, chưa đụng ngày khác): nạp bản hiện hành (tracked) của các ngày còn lại, chỉ `Accept` bản `Draft`; một `SaveChangesAsync`.
- [ ] **Step 4:** Chạy `TripDayEditTests` → PASS.
- [ ] **Step 5:** Commit `feat(trip): accepting one day accepts the whole trip`.

### Task 8: Kiểm tra trên SQL Server thật, tài liệu

**Files:**
- Test: `tests/TripMate.Api.IntegrationTests/Trips/TripsEndpointTests.cs`
- Modify: `docs/UC-10-multi-day-trips-api-contract.md`; Create: `plans/UC-10-multi-day-trips-pr3-progress.md`

- [ ] **Step 1:** Viết hai `[SqlServerFact]`, qua HTTP, dùng `SeedSqlAsync` và `Factory` sẵn có:
  - `Adjust_TwoDaysAddingTheSamePlaceAtOnce_OnlyOneSucceeds` (nghiệm thu 9): hai `PUT .../items` song song → một `200`, một `422` có `errorCode = trip.place_used_on_another_day` và `dayNo`; điểm đó xuất hiện đúng một lần trong hai bản hiện hành.
  - `Accept_FromTwoDaysAtOnce_ActivatesEveryDayWithoutDeadlock`: hai `POST .../accept` song song → cả hai `200`, mọi ngày `Active`.
- [ ] **Step 2:** `export TRIPMATE_SQLSERVER_TEST_CONNECTION="Server=localhost;Database=master;Integrated Security=True;Encrypt=False;TrustServerCertificate=True"` rồi `dotnet test tests/TripMate.Api.IntegrationTests -c Release --filter "FullyQualifiedName~Trips"` → PASS. Để thấy test thứ nhất bắt được lỗi, chạy một lần với `AcquireTripAsync` tạm bỏ khóa, rồi khôi phục.
- [ ] **Step 3:** Cập nhật contract: mã lỗi mới, chấp nhận cả chuyến, bỏ ghi chú "chờ BE 3".
- [ ] **Step 4:** Chạy đủ: Application, Infrastructure, `CandidatePoolReplay` (13/13), API `Trips|Itineraries|Scheduling|Rerouting|Navigation`, `dotnet format --verify-no-changes` cho file đã đổi. Ghi số liệu vào file tiến độ.
- [ ] **Step 5:** Commit `docs(trip): document the trip-day rules of BE 3`.

## Không nằm trong BE 3

Một nhóm du lịch cho cả chuyến (BE 4), chuyển điểm giữa các ngày, Web, Mobile.

## Sau khi code xong

Một reviewer độc lập xem cả nhánh nếu bạn đồng ý. PR của BE 3 mở **sau khi #327 merge**; nếu #327 phải sửa theo review thì merge phần sửa vào nhánh này.
