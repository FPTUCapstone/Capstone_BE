# UC-10 BE 3: tiến độ và bàn giao (14/12/2026)

Nhánh `feature/uc10-multi-day-trips-edit-accept` (worktree `_wt/Capstone_BE_trips3`), tách từ `3423777f` của BE 2. **Chưa push, chưa mở PR.**
Kế hoạch: `UC-10-multi-day-trips-pr3-edit-accept-plan.md`. Contract: `docs/UC-10-multi-day-trips-api-contract.md`.

## Đã làm

Task 1 → 8 của kế hoạch, gồm 4 lưu ý khi duyệt, và một lỗi do reviewer độc lập tìm ra:

- **Important, đã sửa:** ngày của chuyến đã đi xong, `Completed` hoặc `Cancelled` vẫn tạo lại được, làm nhả điểm cho ngày khác.
  Nay trả `itinerary.invalid_state`. Lịch một ngày giữ nguyên (xem "Việc để sau").

## Kiểm tra đã chạy (Release, máy local, SQL Server thật)

| Bộ test | Kết quả |
| --- | --- |
| Application | 8244 qua (trước bản sửa); phần lịch, chuyến, đổi lộ trình sau bản sửa: 558 qua |
| Infrastructure | 1513 qua, 5 bỏ qua |
| CandidatePoolReplay | 13/13 |
| API integration, toàn bộ | 2581 qua, 42 bỏ qua (trước bản sửa) |
| API Trips, Itineraries, Scheduling, Rerouting, Navigation, Routes (sau bản sửa) | 480 qua, 10 bỏ qua |
| Hai thao tác cùng lúc | qua 6/6 lần; bỏ khóa chuyến thì đỏ (500 do deadlock) |

## Người duyệt PR cần biết

- Kiểm tra "ngày đã đi xong" khi chấp nhận và tạo lại chỉ áp dụng cho ngày thuộc chuyến.
- Ngày kết thúc khi còn điểm bỏ qua có `CompletionReason = TravelerStopped`, không phải `RouteFinished`, nên vẫn sửa được
  (quy tắc TM-58 hiện có). Điểm bỏ qua vẫn chặn ở ngày khác chừng nào còn trong lịch; khách xóa nó khỏi ngày đó thì ngày khác
  thêm được.
- Sửa một ngày sẽ bỏ khỏi danh sách của chuyến cả điểm bắt buộc của ngày mà không còn trong các stop gửi lên (công thức đã duyệt).

## Việc để sau (không thuộc BE 3)

- Lịch **một ngày** đã đi xong vẫn tạo lại được, trong khi sửa thì bị chặn. Có từ trước.
- `planning.Itineraries` chưa có index theo `scheduling_request_id` trong `database/tripmate_schema_v7.sql`: dưới serializable có thể
  quét cả bảng và gây deadlock giữa các khách khác nhau. Có từ trước; cần kiểm tra trên Azure rồi quyết định migration.
- Test đồng thời trên SQL không dùng barrier để ép hai request chồng nhau.
- `TripDayPlaces.ReservedAsync` chạy hơn một lần trong một thao tác.
- Flake có sẵn: `AuditLogOutcomeTests.Queries_ExposeRecordedOutcomeAndBusinessReason` (regex che dữ liệu giới hạn 100 ms).

## Tiếp theo

1. PR #327 (BE 2) được duyệt và merge. CI của nó đã xanh.
2. Nếu #327 phải sửa theo review: merge phần sửa vào nhánh này, chạy lại test.
3. Push và mở PR BE 3 vào `develop`.
4. BE 4 (một nhóm du lịch cho cả chuyến), rồi Web, Mobile; hỏi trước khi bật `Trips__Enabled`.
