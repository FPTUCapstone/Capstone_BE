# UC-10 BE 2: bàn giao (13/12/2026)

Đọc file này trước, rồi đến kế hoạch `plans/UC-10-multi-day-trips-pr2-create-read-plan.md` và hợp đồng API `docs/UC-10-multi-day-trips-api-contract.md`.

## Trạng thái

- Nhánh `feature/uc10-multi-day-trips-create-read`, từ `origin/develop` `54547c58`. Đã push, **đã mở PR vào `develop`, chưa merge.**
- 10 task trong kế hoạch đã xong. Một reviewer độc lập đã soát cả nhánh: không có lỗi Critical hay High.
- Không có migration, không file nào trong `database/`.
- Cờ `Trips__Enabled` mặc định tắt. Chưa đổi biến nào trên Railway.

## Việc còn lại

1. Member review PR; CI phải xanh trước khi merge.
2. Sau merge và deploy: hỏi Trúc trước khi bật `Trips__Enabled`, rồi chạy kịch bản UAT `Handoff/UC-10-BE2-kich-ban-UAT.md` (có phần đo thời gian trên Railway), đo xong tắt cờ.
3. Chạy test trên máy dev ghi đè vài file JSON trong `tests/.../Features/Scheduling/Golden`; không commit.

## Kết quả review độc lập (4 lỗi Low)

| Lỗi | Xử lý |
| --- | --- |
| Lúc lưu không kiểm tra điểm kết thúc còn `Active` | Đã sửa, test `Create_EndPlaceDeactivatedWhilePlanning_DoesNotSave` (RED rồi GREEN) |
| Lỗi ngắn hạn của một ngày có thể bị lưu thành `Failed` | Không xảy ra: bộ xếp chỉ trả `ConstraintsInfeasible` hoặc `GenerationTimedOut`, lỗi Mapbox là exception và được xử lý riêng |
| Gửi lại cùng key nhưng viết số khác (`500000.0` thay `500000`) bị 409 | Để nguyên: client gửi lại đúng body cũ. Nếu muốn, chuẩn hóa số thập phân trước khi băm |
| `GET /trips/{id}` của người khác trả 403, không tồn tại trả 404 | Để nguyên theo hợp đồng API; đổi nếu team muốn 404 cho cả hai |

## Đã kiểm tra

Số liệu ở mục "Kết quả kiểm tra" cuối file.

- Phần lớn test mới được viết cùng lúc với code, **không chạy bước RED riêng** (thiếu thời gian vì lịch mất điện).
- `dotnet format --verify-no-changes` trên file đã đổi: máy Windows báo 13 lỗi xuống dòng ở 3 file (`ItineraryVersionService.cs`, `GetItineraryDetailQueryHandler.cs`, `CreateSchedulingRequestCommandHandler.cs`), đều ở **dòng cũ có sẵn** quanh chú thích trong chuỗi LINQ, file lưu LF đúng `.gitattributes`. CI Linux là căn cứ.

## Chỗ nên soi kỹ (người viết tự thấy, chưa có test hoặc chưa làm)

1. Lúc chờ một request khác cùng key, `CreateTripCommandHandler` mở lại giao dịch giữ chỗ mỗi 100 ms (API một ngày chỉ đọc không khóa). Đúng nhưng tốn khóa hơn.
2. Tạo chuyến chưa có kiểm tra snapshot hash như lịch một ngày; lúc lưu chỉ kiểm tra POI đã dùng còn `Active` (đã ghi trong kế hoạch).
3. Dòng gộp `groupTrips=true` được sắp xếp theo ngày đại diện, không theo trạng thái gộp.
4. `GET /trips/{id}` tính "đã đi hết" theo mọi phiên của lịch (như chi tiết lịch); danh sách chỉ tính phiên của chính người xem (như danh sách cũ).
5. Đổi tuyến (rerouting) trên ngày của chuyến chưa có test riêng (dùng chung `TripDayEnd` và giữ nguyên request của ngày); sửa điểm, làm lại, chấp nhận trên ngày cuối đã có test SQL.
6. Test SQL "lưu lỗi ở ngày 2" tạo sẵn một request trùng `DayKey` để làm hỏng giao dịch; API trả lỗi 500 trong tình huống này.
7. Trước BE 3: làm lại hoặc sửa một ngày **có thể lấy điểm đang dùng ở ngày khác** (đã thấy trên SQL khi làm lại Ngày 1). Đúng phạm vi, nhưng không bật cờ cho người dùng thật trước BE 3. Giới hạn đa dạng cũng làm ngày có điểm tự chọn hay báo `itinerary.no_alternative` khi ít danh mục.

## Đã sửa và kiểm thêm sau khi 10 task xong (16:20–16:30)

- Sửa lỗi: khóa giữ chỗ 60 giây có thể hết trước lần gia hạn đầu tiên (xếp hạng AI + bảng chia lại + xếp thử), khi đó khách nhận 503 "đang được tạo bởi yêu cầu khác" dù không có ai. Nay gia hạn thêm sau khi xếp hạng (`TripPlanner.PlanAsync`). Test RED rồi GREEN: `Create_SlowRankingAndRebalance_KeepsTheLease`.
- Thêm test SQL đầu-cuối: chuyến có nơi ở, điểm tự chọn, ngân sách, nghỉ tự động, nghỉ trưa; đọc chuyến, đọc chi tiết, gộp danh sách; sửa ngày cuối vẫn về đúng điểm xuất phát và `GET /trips/{id}` trỏ sang phiên bản mới; rồi chấp nhận ngày đó.
- Thêm test SQL: làm lại ngày cuối xuất phát từ nơi ở vẫn về điểm xuất phát của chuyến.

## Quyết định khác kế hoạch

| Quyết định | Lý do | Nếu sai thì |
| --- | --- | --- |
| `DayPlanner` nằm ở `Scheduling/Planning`, không ở `Scheduling/Common` | `Common` nằm trong hash của báo cáo so sánh solver đã commit, thêm file ở đó làm đỏ test | Chuyển một file |
| Chia lại điểm chọn dùng một bảng Mapbox chung; trên 24 điểm (chọn + điểm đầu/cuối) thì bỏ bước chia lại | Giữ ≤ 3.000 element mỗi chuyến | Chuyến khoảng 22 điểm chọn trở lên có ngày vượt giờ thay vì được chuyển điểm |
| Khi không có điểm gợi ý nào, mỗi ngày giữ ít nhất 1 điểm chọn | Thành bản nháp vượt giờ thay vì báo lỗi | Thêm một ngày vượt giờ |
| Điểm kết thúc chuyến không được gợi ý làm điểm tham quan | Tránh vừa ghé vừa về cùng một chỗ | Bớt một gợi ý |
| `lodgingPoiId` không tồn tại bị từ chối trước khi giữ chỗ | `Trips.lodging_poi_id` có khóa ngoại | Lần gọi đó không được lưu để trả lại |

## Kết quả kiểm tra

(chạy trên máy dev, SQL Server cục bộ)

| Lần chạy | Pass | Fail | Skip |
| --- | --- | --- | --- |
| Mốc trước khi sửa (Release): CandidatePoolReplay | 13 | 0 | 0 |
| Mốc trước khi sửa: Infrastructure.UnitTests | 1513 | 0 | 5 |
| Mốc trước khi sửa: Application.UnitTests | 8119 | 0 | 0 |
| Mốc trước khi sửa: Api.IntegrationTests | chưa chạy xong | | |
| Sau khi sửa: Application `Features.Trips` (Debug) | 88 | 0 | 0 |
| Sau khi sửa: Api.IntegrationTests phần Itineraries, Scheduling, Trips (trước bản sửa deadlock) | 172 | 0 | 9 |
| Sau bản sửa deadlock: Api.IntegrationTests `Trips` | 10 | 0 | 0 |
| Toàn bộ Release trên `a8212afc`: CandidatePoolReplay | 13 | 0 | 0 |
| Toàn bộ Release trên `a8212afc`: Infrastructure.UnitTests | 1513 | 0 | 5 |
| Toàn bộ Release trên `a8212afc`: Application.UnitTests | 8205 | 0 | 0 |
| Sau bản sửa khóa giữ chỗ: Application `Features.Trips` (Debug) | 90 | 0 | 0 |
| Api.IntegrationTests `Trips` (Debug, SQL cục bộ, gồm 2 test SQL mới) | 12 | 0 | 0 |
| Toàn bộ Release trên `a8212afc`: Api.IntegrationTests | 2577 | 0 | 42 |
| Release trên `22c07ad8`: CandidatePoolReplay | 13 | 0 | 0 |
| Release trên `22c07ad8`: Infrastructure.UnitTests | 1513 | 0 | 5 |
| Release trên `22c07ad8`: Application.UnitTests | 8209 | 0 | 0 |
| Release trên `22c07ad8`: Api.IntegrationTests phần Trips, Itineraries, Scheduling | 174 | 0 | 9 |
| Sau bản sửa cuối `4b12539a` (Debug): Application `Features.Trips` | 91 | 0 | 0 |
| Sau bản sửa cuối `4b12539a` (Debug): Api.IntegrationTests `Trips` | 12 | 0 | 0 |
