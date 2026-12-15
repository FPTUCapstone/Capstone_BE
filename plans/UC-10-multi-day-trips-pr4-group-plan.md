# UC-10 BE 4: một nhóm du lịch cho cả chuyến

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Tạo nhóm một lần từ bất kỳ ngày nào của chuyến; thành viên xem và đi được mọi ngày; người ngoài nhóm không xem được ngày nào.

**Architecture:** `TravelGroups.trip_id` (đã có trong database từ PR 1) được ghi khi nhóm tạo trên một ngày của chuyến. Mọi chỗ đang nối nhóm với lịch bằng `itinerary_id` / `scheduling_request_id` được mở thêm đường `trip_id`. Lịch một ngày giữ `trip_id` rỗng và không đổi hành vi.

**Tech Stack:** .NET 10, MediatR, EF Core Database-First, SQL Server `sp_getapplock`, xUnit + FluentAssertions.

**Spec:** `specs/UC-10-multi-day-trips-spec.md` (đã duyệt 13/12), mục 5.4, 9, 10 (tiêu chí 3, 5).

**Nhánh:** `feature/uc10-multi-day-trips-group` (worktree `_wt/Capstone_BE_trips5`), tách từ `origin/develop` `71f47587`.

## Global Constraints

- Không có migration: cột `social.TravelGroups.trip_id` và index `UX_TravelGroups_Trip_Active` đã chạy trên Azure.
- Lịch một ngày (`SchedulingRequest.TripId == null`) giữ nguyên hành vi.
- Hành vi mới đi theo dữ liệu (`TripId`), không phụ thuộc cờ `Trips__Enabled`.
- Mọi điều kiện so `trip_id` phải kèm `tripId != null`: nếu không, EF dịch `null == null` thành `IS NULL` và khớp với mọi nhóm của lịch đơn.
- Quyền ghi không đổi: chỉ chủ chuyến sửa, tạo lại, chấp nhận (`OwnerPermissionRequired` đã có).
- Mã lỗi mới: `travel_group.trip_already_grouped` (HTTP 409). Chuỗi lỗi tiếng Anh, client dịch theo mã.
- File `.cs` xuống dòng LF, không có newline cuối; không chuỗi ma thuật; không `AsNoTracking` cho thực thể sẽ sửa.
- Commit sau mỗi task, không attribution. Không push, không mở PR khi chưa được đồng ý.
- Không commit các file Golden JSON bị test sửa (`git checkout -- tests/TripMate.Application.UnitTests/Features/Scheduling/Golden`).

## Quyết định cần duyệt (spec không ghi hoặc ghi chưa rõ)

| # | Quyết định | Phương án khác |
| --- | --- | --- |
| D1 | Spec ghi "rời nhóm và xóa thành viên (chặn khi đang dẫn đường ở bất kỳ ngày nào)". Hiện nay hệ thống **không từ chối** rời hay xóa, mà **ngắt phiên dẫn đường** đang dựa vào quyền của nhóm. Giữ cách này và áp cho mọi ngày. | Từ chối rời, xóa thành viên khi đang dẫn đường. |
| D2 | Chuyến đã có nhóm đang hoạt động thì tạo thêm bị `409 trip_already_grouped`. Áp dụng cả khi chủ chuyến đã rời nhóm: nhóm còn người thì chủ chuyến không tạo được nhóm mới. | Cho chủ chuyến đã rời tạo nhóm mới (trái "mỗi chuyến tối đa một nhóm"). |
| D3 | Thành viên nhóm đọc được `GET /trips/{id}` (spec 8 cần màn chuyến; hiện chỉ chủ chuyến đọc được, người khác nhận 403). Trả đúng nội dung như chủ chuyến, gồm ngân sách: chi tiết lịch hiện đã cho thành viên thấy ngân sách. | Ẩn ngân sách với thành viên. |
| D4 | Danh sách hội thoại thêm trường `tripId`; `itineraryTitle` là tên chuyến nếu chuyến có tên. `itineraryId` vẫn là ngày dùng để tạo nhóm. Client dùng `tripId` để biết Ngày 2 đã có nhóm. | Không đổi response. |
| D5 | Không backfill: Azure ngày 14/12 có 0 nhóm gắn vào ngày của chuyến. Kiểm lại trước khi bật cờ. | Viết script điền `trip_id`. |
| D6 | Màn theo dõi của Admin: phiên đi ở ngày nào của chuyến cũng khớp nhóm của chuyến (tìm theo tên, đếm người, chi tiết). | |

## Bổ sung khi duyệt (14/12)

Người dùng duyệt D1–D6 kèm các điểm sau; chúng thắng phần mô tả task nếu khác.

| # | Task | Yêu cầu |
| --- | --- | --- |
| B1 | 5 | Nhánh khớp theo `TripId` bắt buộc `group.Status == TravelGroupStatus.Active`; test có thêm nhóm cũ đã `Closed` trên cùng chuyến: không làm lệch số người, tên nhóm, danh sách nhóm ở chi tiết. |
| B2 | 1 | Kiểm `itinerary.TravelerUserId == request.HostUserId` **trước** `AcquireTripAsync`. `TravelGroup` từ chối `tripId is <= 0`. |
| B3 | 2 | `TripResponse` thêm `bool IsOwner = true`: thành viên đọc thì `false`. |
| B4 | 1, 4 | `CreateTravelGroupResponse`, `JoinTravelGroupResponse`, `GetTravelGroupMembersResponse` thêm `long? TripId = null`, nếu không phát sinh rắc rối. |
| B5 | 4 | `itineraryTitle` chỉ dùng tên chuyến khi `!string.IsNullOrWhiteSpace(tripTitle)`. |

## Review Focus

1. `tripId` rỗng khớp nhầm mọi nhóm của lịch đơn (lộ lịch người khác). Test ở Task 2.
2. Thành viên bị xóa hoặc đã rời vẫn đọc được ngày khác hoặc `GET /trips`. Test ở Task 2.
3. Hai lần tạo nhóm cùng lúc cho một chuyến phải ra một 201 và một 409, không 500. Test SQL ở Task 1.
4. Nhóm đã đóng không chặn tạo nhóm mới và không còn cho quyền. Test ở Task 1, 2.
5. Thành viên đang đi Ngày 3 rời nhóm tạo ở Ngày 1: phiên phải bị ngắt. Test ở Task 3.

## Ngoài phạm vi

Web, Mobile; thông báo cho thành viên khi chủ chuyến sửa một ngày; chia sẻ hoặc đánh giá cả chuyến. Chat và chia sẻ vị trí đã đi theo nhóm, không gắn với ngày nào, nên không cần sửa. Hạn chế có sẵn, không sửa ở đây: màn Admin khớp nhóm của lịch đơn theo đúng phiên bản lịch lúc tạo nhóm.

---

### Task 1: Nhóm mang `trip_id`, mỗi chuyến một nhóm đang hoạt động

**Files:**
- Modify: `src/TripMate.Domain/Entities/TravelGroup.cs`, `src/TripMate.Infrastructure/Persistence/Configurations/TravelGroupConfiguration.cs`
- Modify: `src/TripMate.Application/Common/Interfaces/ITravelGroupCreationLock.cs`, `src/TripMate.Infrastructure/Persistence/SqlServerTravelGroupCreationLock.cs`
- Modify: `src/TripMate.Application/Features/TravelGroups/CreateTravelGroup/CreateTravelGroupCommandHandler.cs`, `.../TravelGroups/Common/TravelGroupErrorCodes.cs`, `src/TripMate.Api/Common/ApiControllerBase.cs`
- Modify (thêm thành viên interface): `NoOpTravelGroupCreationLock` trong test Application và `TripMateApiFactory.cs`
- Test: `tests/.../TravelGroups/CreateTravelGroup/CreateTravelGroupCommandHandlerTests.cs`; Create: `tests/TripMate.Api.IntegrationTests/Trips/TripGroupSqlServerTests.cs`

**Interfaces:**
- Produces: `TravelGroup.TripId : long?`; `TravelGroup.Create(long itineraryId, long hostUserId, string name, DateTimeOffset createdAtUtc, long? tripId = null)`; `ITravelGroupCreationLock.AcquireTripAsync(long tripId, CancellationToken)` (resource `TripMate:TravelGroupTrip:{tripId}`); `TravelGroupErrorCodes.TripAlreadyGrouped`.

- [ ] Test unit, chạy đỏ:
  - `Create_OnATripDay_StoresTheTrip`: nhóm tạo từ itinerary của Ngày 2 có `TripId` bằng chuyến.
  - `Create_OnASingleDay_HasNoTrip`: `TripId` rỗng; vẫn tạo được nhóm thứ hai cho cùng lịch (hành vi cũ).
  - `Create_WhenTheTripAlreadyHasAnActiveGroup_ReturnsConflict`: nhóm ở Ngày 1 rồi tạo ở Ngày 2 với key mới → `travel_group.trip_already_grouped`, vẫn chỉ một nhóm.
  - `Create_AfterTheTripGroupClosed_Succeeds`.
  - `Create_ReplayedKeyOnATrip_ReturnsTheSameGroup` (không trả 409).
- [ ] Sửa code. Thứ tự trong transaction: khóa (host, key) → đọc `TripId` của lịch theo khóa chính → nếu có chuyến thì `AcquireTripAsync` → mới tới các bước hiện có; kiểm "chuyến đã có nhóm" sau bước trả lại request cũ. Lấy khóa chuyến trước mọi truy vấn khóa khoảng để hai request song song không deadlock.
- [ ] Test SQL (`[SqlServerFact]`, dựng database như `MultiDayTripsMigrationSqlServerTests`): `TwoConcurrentCreates_GiveOneGroupAndOneConflict` (khóa thật, hai `DbContext`, key khác nhau; không ngoại lệ).
- [ ] Chạy: `dotnet test tests/TripMate.Application.UnitTests -c Release --filter "FullyQualifiedName~CreateTravelGroup"` và test SQL với `TRIPMATE_SQLSERVER_TEST_CONNECTION`. Expected: pass hết.
- [ ] Commit `feat(groups): one active travel group per trip (UC-10)`.

### Task 2: Thành viên xem được mọi ngày và màn chuyến

**Files:**
- Modify: `.../Itineraries/Common/ItineraryAccessService.cs`, `.../Itineraries/List/ListMyItinerariesQueryHandler.cs`, `.../Trips/Get/GetTripQueryHandler.cs`
- Create: `tests/.../Features/Trips/TripGroupAccessTests.cs` (dựng chuyến bằng `TripDays.CreateAsync`)

**Interfaces:**
- Consumes: `TravelGroup.TripId`.
- Produces: không đổi chữ ký nào.

- [ ] Test, chạy đỏ:
  - `Member_CanOpenEveryDay`: nhóm ở Ngày 1, `ResolveCurrentAsync` thành công cho Ngày 2 với `IsOwner == false`.
  - `Outsider_CannotOpenAnyDay`.
  - `MemberOfASingleDayGroup_CannotOpenOtherItineraries` (người khác, cả ngày của chuyến lẫn lịch đơn).
  - `RemovedOrLeftMember_AndClosedGroup_GiveNoAccess`.
  - `List_Member_SeesAllDays`; `List_Member_GroupTrips_SeesOneRowWithTheWholeTrip` (`StopCount`, `ValidFrom`, `ValidTo` của cả chuyến).
  - `GetTrip_Member_Reads`; `GetTrip_OutsiderOrRemovedMember_IsDenied`.
- [ ] Sửa code: quyền thành viên = nhóm đang hoạt động có (cùng `scheduling_request_id` **hoặc** `tripId != null && group.TripId == tripId`) và người đó là thành viên đang hoạt động. Danh sách: `groupRequestIds` nối thêm mọi request của các chuyến đó.
- [ ] Chạy `--filter "FullyQualifiedName~TripGroupAccess|FullyQualifiedName~ListMyItineraries|FullyQualifiedName~Features.Trips."`. Expected: pass hết.
- [ ] Commit `feat(groups): members see every day of a trip (UC-10)`.

### Task 3: Rời nhóm, xóa thành viên ngắt dẫn đường ở mọi ngày

**Files:**
- Create: `.../TravelGroups/Common/GroupItineraryScope.cs`
- Modify: `.../LeaveTravelGroup/LeaveTravelGroupCommandHandler.cs`, `.../RemoveGroupMember/RemoveGroupMemberCommandHandler.cs`
- Test: hai file test handler tương ứng.

**Interfaces:**
- Produces: `internal static Task<bool> GroupItineraryScope.CoversAsync(IApplicationDbContext dbContext, TravelGroup group, long itineraryId, CancellationToken cancellationToken)`: đúng khi là itinerary neo, cùng request với nó, hoặc (`group.TripId != null`) thuộc cùng chuyến.

- [ ] Test, chạy đỏ: `Leave_WhileNavigatingAnotherTripDay_RevokesTheSession`; `Remove_WhileNavigatingAnotherTripDay_RevokesTheSession`; `Leave_WhileNavigatingOwnItinerary_KeepsTheSession`.
- [ ] Hai handler dùng chung `CoversAsync` thay cho đoạn đang lặp.
- [ ] Chạy `--filter "FullyQualifiedName~LeaveTravelGroup|FullyQualifiedName~RemoveGroupMember"`. Expected: pass hết.
- [ ] Commit `feat(groups): leaving a trip group ends navigation on any of its days (UC-10)`.

### Task 4: Danh sách hội thoại có `tripId`

**Files:**
- Modify: `.../TravelGroups/GetConversations/GetTravelGroupConversationsResponse.cs`, `...QueryHandler.cs`
- Test: `GetTravelGroupConversationsQueryHandlerTests.cs`

**Interfaces:**
- Produces: `TravelGroupConversationResponse(..., string? AvatarUrl = null, long? TripId = null)`.

- [ ] Test, chạy đỏ: `TripGroup_ReturnsTripIdAndTripTitle`; `TripGroupWithoutTripTitle_KeepsTheItineraryTitle`; `SingleDayGroup_HasNoTripId`.
- [ ] Sửa code.
- [ ] Chạy `--filter "FullyQualifiedName~GetTravelGroupConversations"`. Expected: pass hết.
- [ ] Commit `feat(groups): conversations say which trip a group is for (UC-10)`.

### Task 5: Màn theo dõi chuyến của Admin

**Files:**
- Modify: `.../Admin/ActiveTrips/GetList/GetActiveTripsQueryHandler.cs`, `.../GetDetails/GetActiveTripDetailsQueryHandler.cs`
- Test: các test ActiveTrips hiện có (Application và `ActiveTripsSqlServerTests.cs`, `ActiveTripDetailsSqlServerTests.cs`).

- [ ] Test, chạy đỏ (phiên đi ở Ngày 2, nhóm tạo ở Ngày 1): tìm theo tên nhóm ra phiên; `travelersOnTrip` đếm thành viên; dòng danh sách có tên nhóm và số người; chi tiết có nhóm và thành viên.
- [ ] Sửa code: khớp `group.ItineraryId == session.ItineraryId` hoặc (`group.TripId != null` và bằng chuyến của phiên).
- [ ] Chạy `--filter "FullyQualifiedName~ActiveTrip"` ở cả hai project test. Expected: pass hết.
- [ ] Commit `feat(admin): active trips show the trip group on every day (UC-10)`.

### Task 6: Kiểm luồng qua API, tài liệu, kiểm tra cả bộ

**Files:**
- Test: `tests/TripMate.Api.IntegrationTests/Trips/TripsEndpointTests.cs`
- Modify: `docs/UC-10-multi-day-trips-api-contract.md`

- [ ] Test API (tiêu chí 3): chủ tạo chuyến, tạo nhóm từ Ngày 1; thành viên mở được chi tiết mọi ngày và `GET /trips/{id}`; người ngoài nhận 403; tạo nhóm lần hai nhận 409 đúng `errorCode`.
- [ ] Tài liệu: bỏ ghi chú "nhóm theo từng ngày", thêm mục nhóm (quy tắc, lỗi 409, `tripId` ở hội thoại, thành viên đọc được chuyến, chỉ chủ chuyến sửa), sửa dòng Status đã cũ.
- [ ] Chạy toàn bộ: `dotnet build -c Release`; `dotnet test -c Release` (Application, Infrastructure, Api Integration, có biến SQL); `dotnet format TripMate.slnx --verify-no-changes`. Expected: 0 fail (test `AuditLogOutcomeTests` hay chập chờn thì chạy lại riêng và ghi rõ).
- [ ] Commit `docs(trip): group rules for multi-day trips (UC-10)`.

## Sau khi xong

Một reviewer độc lập đọc cả nhánh (như BE 3), rồi hỏi trước khi push và mở PR. UAT API trên production chạy sau khi merge, cần hỏi trước khi bật cờ. Báo Antigravity khi phần nhóm của Web và Mobile có thể bắt đầu.
