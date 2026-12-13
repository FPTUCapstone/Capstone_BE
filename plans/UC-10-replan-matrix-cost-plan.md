# UC-10 Re-plan Matrix Cost Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Xếp lại lịch chỉ xin Mapbox bảng cho những điểm có thể được dùng, lịch xếp ra như cũ.

**Architecture:** Lọc thêm một lần trong `ItineraryVersionService.BuildEvaluationContextAsync`, **sau**
`LimitMatrixCandidates`. Mọi đường dùng ngữ cảnh đánh giá (xếp lại, chèn điểm "Mới", gợi ý, đổi lộ trình) được lợi.
Bộ xếp thứ tự cố định, đường tạo lịch và xem trước không đổi.

**Tech Stack:** .NET 10, xUnit, FluentAssertions, `TestDbContext`.

**Spec:** `specs/UC-10-replan-matrix-cost-spec.md` (duyệt 13/12/2026)

## Global Constraints

- Điều kiện giữ ứng viên: `keepIds.Contains(candidate.Id) || ItineraryScheduleEvaluator.IsQualifiedRestCandidate(candidate)`.
- Lọc sau `LimitMatrixCandidates`, không trước.
- Thứ tự điểm, giờ, điểm nghỉ, điểm "Mới", cảnh báo vượt giờ, mã lỗi giữ nguyên.
- Tạo lịch và xem trước không đổi số lần gọi Mapbox.
- Không migration, không đổi contract API. File `.cs` dùng LF, không có dòng trống cuối file.
- Commit cục bộ, không thêm dòng ghi công; **push và mở PR phải hỏi trước**.

## Quyết định: không bỏ điểm nghỉ khi `RestPreference.None`

Đã kiểm tra: `NeedsRest` luôn trả `false` với `None`, và nghỉ trưa tạo mục nghỉ không gắn địa điểm, nên bỏ thêm là
an toàn. Vẫn giữ điều kiện theo spec vì:

1. **Hiện chưa tiết kiệm được gì.** Azure (13/12) không có danh mục `Rest area`, `Rest stop`, `Coffee shop`. Danh mục
   ăn uống duy nhất là "Ẩm thực", đã bị lọc trước đó. Số ứng viên điểm nghỉ thêm vào bảng đang là 0.
2. Bảng chèn điểm "Mới" là xuất phát + về + các điểm trong lịch + tối đa 20 điểm dọc đường. Lịch từ 4 điểm trở lên
   vượt 25 dù có bỏ hay không.
3. Thêm điều kiện sẽ buộc bộ lọc đi theo luật của `NeedsRest`; luật đó đổi thì điểm nghỉ mất mà không báo lỗi.

Xét lại khi catalog có danh mục điểm nghỉ.

**Ước tính cập nhật:** vì chưa có ứng viên điểm nghỉ, kịch bản đã đo (5.296) sẽ còn tối đa khoảng 600 element
(2 request: 16 và tối đa 576), ở đầu thấp của khoảng ghi trong spec.

## Review Focus

1. Điểm kết thúc là một địa điểm không nằm trong lịch: vẫn xếp được, bảng kết thúc ở địa điểm đó.
2. Nhiều phương án đánh giá cùng lúc (gợi ý): một bảng chứa mọi điểm của mọi phương án.
3. Điểm khách chọn thuộc danh mục ăn uống (ghé ăn): không bị bỏ.
4. Chỗ nghỉ thuộc `Rest area`, `Rest stop`, `Coffee shop`: vẫn được chèn như trước.
5. Địa điểm trong bán kính nhưng ngoài dải dọc đường: không xuất hiện trong bảng chèn điểm "Mới".

---

### Task 1: Ngữ cảnh đánh giá chỉ giữ điểm dùng được

**Files:**
- Modify: `src/TripMate.Application/Features/Itineraries/Common/ItineraryVersionService.cs`
  (`BuildEvaluationContextAsync`, ngay sau lời gọi `LimitMatrixCandidates`)
- Test: `tests/TripMate.Application.UnitTests/Features/Itineraries/ItineraryVersionServiceDraftOverflowTests.cs`

**Interfaces:**
- Không đổi chữ ký public nào.
- Test helper mới: `RecordingRouteDurationProvider : IRouteDurationProvider` có `List<RoutePoint[]> Requests`, trả bảng
  giống `FixedRouteDurationProvider`; `long[] PoiIds(RoutePoint[] request)` lấy các `PoiId` khác null.
- `AddRequestAsync` thêm `RestPreference restPreference = RestPreference.None, long? endPoiId = null`
  (truyền `endPoiId` và `returnToStart: endPoiId is null`).

- [ ] **Step 1: Lấy baseline**

Run: `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~Features.Itineraries|FullyQualifiedName~Features.Rerouting"`
Expected: PASS

- [ ] **Step 2: Viết test**

```csharp
[Fact]
public async Task CreateAdjustedVersion_AsksRoutesOnlyForTheStops()
{
    await using var dbContext = TestDbContext.Create();
    var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
    var lunch = await AddPoiAsync(dbContext, "Food & Drink", "Noodle House");
    await AddPoiAsync(dbContext, "Nature", "Riverside Park");
    var request = await AddRequestAsync(dbContext, availableMinutes: 480);
    var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false), (lunch.Id, 60, false));
    var routes = new RecordingRouteDurationProvider();

    var result = await new ItineraryVersionService(dbContext, routes, NoBufferOptions).CreateAdjustedVersionAsync(
        original, request, [new ItineraryStop(museum.Id), new ItineraryStop(lunch.Id)], CancellationToken.None);

    result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    var asked = routes.Requests.Should().ContainSingle().Subject;
    asked.Should().HaveCount(4); // start, two stops, end
    PoiIds(asked).Should().BeEquivalentTo([museum.Id, lunch.Id]);
}

[Theory]
[InlineData("Rest area")]
[InlineData("Rest stop")]
[InlineData("Coffee shop")]
public async Task CreateAdjustedVersion_KeepsRestPlacesAndStillInsertsARest(string restCategory)
{
    await using var dbContext = TestDbContext.Create();
    var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 180);
    var bridge = await AddPoiAsync(dbContext, "Culture", "Dragon Bridge");
    var restPlace = await AddPoiAsync(dbContext, restCategory, "Break Spot", visitMinutes: 30);
    await AddPoiAsync(dbContext, "Nature", "Riverside Park");
    var request = await AddRequestAsync(dbContext, availableMinutes: 480, restPreference: RestPreference.Auto);
    var original = await AddItineraryAsync(dbContext, request, (museum.Id, 180, false), (bridge.Id, 60, false));
    var routes = new RecordingRouteDurationProvider();

    var result = await new ItineraryVersionService(dbContext, routes, NoBufferOptions).CreateAdjustedVersionAsync(
        original, request, [new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)], CancellationToken.None);

    result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    result.Value.Items.Should().ContainSingle(item => item.Kind == ItineraryItemKind.Rest)
        .Which.PointOfInterestId.Should().Be(restPlace.Id);
    PoiIds(routes.Requests.Should().ContainSingle().Subject)
        .Should().BeEquivalentTo([museum.Id, bridge.Id, restPlace.Id]);
}

[Fact]
public async Task CreateAdjustedVersion_Filling_AsksOnceForTheStopsAndThePlacesAlongTheRoute()
{
    await using var dbContext = TestDbContext.Create();
    var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum", visitMinutes: 240);
    var park = await AddPoiAsync(dbContext, "Nature", "Riverside Park", 16.0480m, 108.2070m);
    var garden = await AddPoiAsync(dbContext, "Nature", "River Garden", 16.0485m, 108.2072m);
    // Inside the 10 km search radius, outside the 2 km corridor.
    await AddPoiAsync(dbContext, "Nature", "North Hill", 16.1000m, StartLongitude);
    var request = await AddRequestAsync(dbContext, availableMinutes: 300);
    var original = await AddItineraryAsync(dbContext, request, (museum.Id, 240, false));
    var routes = new RecordingRouteDurationProvider();

    var result = await new ItineraryVersionService(dbContext, routes, NoBufferOptions).CreateAdjustedVersionAsync(
        original, request, [new ItineraryStop(museum.Id, StayMinutes: 45)], CancellationToken.None);

    result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    result.Value.Items.Where(item => item.AddedByFill).Select(item => item.PointOfInterestId)
        .Should().BeEquivalentTo(new long?[] { park.Id, garden.Id });
    routes.Requests.Should().HaveCount(2);
    PoiIds(routes.Requests[0]).Should().BeEquivalentTo([museum.Id]);
    PoiIds(routes.Requests[1]).Should().BeEquivalentTo([museum.Id, park.Id, garden.Id]);
}

[Fact]
public async Task EvaluateStopVariants_AsksOnceForTheStopsOfEveryVariant()
{
    await using var dbContext = TestDbContext.Create();
    var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
    var bridge = await AddPoiAsync(dbContext, "Culture", "Dragon Bridge");
    var pagoda = await AddPoiAsync(dbContext, "Culture", "Linh Ung Pagoda");
    await AddPoiAsync(dbContext, "Nature", "Riverside Park");
    var request = await AddRequestAsync(dbContext, availableMinutes: 480);
    var routes = new RecordingRouteDurationProvider();

    var result = await new ItineraryVersionService(dbContext, routes, NoBufferOptions).EvaluateStopVariantsAsync(
        request,
        [
            [new ItineraryStop(museum.Id), new ItineraryStop(bridge.Id)],
            [new ItineraryStop(museum.Id), new ItineraryStop(pagoda.Id)],
        ],
        CancellationToken.None);

    result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    result.Value.Should().OnlyContain(evaluation => evaluation.Plan != null);
    PoiIds(routes.Requests.Should().ContainSingle().Subject)
        .Should().BeEquivalentTo([museum.Id, bridge.Id, pagoda.Id]);
}

[Fact]
public async Task CreateAdjustedVersion_WithAnEndPlaceThatIsNotAStop_StillEndsThere()
{
    await using var dbContext = TestDbContext.Create();
    var museum = await AddPoiAsync(dbContext, "Culture", "Cham Museum");
    var station = await AddPoiAsync(dbContext, "Culture", "End Station", 16.0490m, 108.2080m);
    await AddPoiAsync(dbContext, "Nature", "Riverside Park");
    var request = await AddRequestAsync(dbContext, availableMinutes: 480, endPoiId: station.Id);
    var original = await AddItineraryAsync(dbContext, request, (museum.Id, 60, false));
    var routes = new RecordingRouteDurationProvider();

    var result = await new ItineraryVersionService(dbContext, routes, NoBufferOptions)
        .CreateAdjustedVersionAsync(original, request, [new ItineraryStop(museum.Id)], CancellationToken.None);

    result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    var asked = routes.Requests.Should().ContainSingle().Subject;
    asked.Should().HaveCount(3);
    asked[^1].PoiId.Should().Be(station.Id);
}
```

- [ ] **Step 3: Chạy để thấy test lỗi**

Run: `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~ItineraryVersionServiceDraftOverflowTests"`
Expected: các test mới FAIL vì bảng còn chứa địa điểm không dùng (`Riverside Park`, `North Hill`). Test cũ vẫn PASS.
Test nào xanh ngay từ đầu thì xem lại dữ liệu của test đó.

- [ ] **Step 4: Lọc ứng viên**

Ngay sau lời gọi `LimitMatrixCandidates`, giữ lại theo điều kiện ở Global Constraints. Thêm một comment ngắn nêu lý do:
bộ xếp thứ tự cố định chỉ dùng các điểm dừng và chỗ nghỉ, còn mỗi điểm thừa làm bảng Mapbox to thêm.

- [ ] **Step 5: Chạy lại**

Run: lệnh ở Step 1
Expected: PASS

- [ ] **Step 6: Kiểm tra toàn bộ**

Run: `dotnet build TripMate.slnx`, rồi `dotnet test TripMate.slnx` (chạy nền, khoảng 20 phút)
Expected: 0 lỗi build. Test pass; nếu chỉ `GoldenSnapshotTests` `incumbent-valid-c20-m2-none-s10` hoặc
`SolverAllocationBaselineTests` fail thì chạy riêng hai lớp đó và ghi kết quả trong báo cáo (đã gặp trên `develop`
khi máy tải nặng).
Run: `git checkout -- tests/TripMate.Application.UnitTests/Features/Scheduling/Golden`
Run: `git status --short` — chỉ còn file của kế hoạch này

- [ ] **Step 7: Commit**

```bash
git add specs/UC-10-replan-matrix-cost-spec.md plans/UC-10-replan-matrix-cost-plan.md src/TripMate.Application/Features/Itineraries/Common/ItineraryVersionService.cs tests/TripMate.Application.UnitTests/Features/Itineraries/ItineraryVersionServiceDraftOverflowTests.cs
git commit -m "fix(itineraries): ask routes only for places a re-plan can use (UC-10)"
```

---

## Sau khi merge: đo trên production

Bằng tài khoản test: tạo lịch 2 điểm, rút số phút một điểm để xếp lại. Lọc log `Mapbox matrix call`, cộng `elements`
theo `requestId`, so với 5.296 và ghi vào file tiến độ.