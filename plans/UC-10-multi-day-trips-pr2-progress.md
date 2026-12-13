# UC-10 BE 2: bàn giao (cập nhật 13/12/2026, 17:08)

Đọc file này trước, rồi đến hợp đồng API `docs/UC-10-multi-day-trips-api-contract.md` và kế hoạch `plans/UC-10-multi-day-trips-pr2-create-read-plan.md`.

## Đang ở đâu

| Mục | Tình trạng |
| --- | --- |
| PR | [BE #327](https://github.com/FPTUCapstone/Capstone_BE/pull/327) vào `develop`, **đang mở, chưa merge**, chưa ai approve |
| Nhánh | `feature/uc10-multi-day-trips-create-read`, tách từ `develop` `54547c58`; lúc 17:05 `develop` chưa có commit mới |
| CI | `gate` đạt; `test` đang chạy lúc ghi (thường 25–32 phút). Commit cập nhật file này làm CI chạy lại. Xem: `gh pr checks 327` |
| Code | 10 task trong kế hoạch đã xong; commit code cuối `4b12539a` |
| Review | Một reviewer độc lập soát cả nhánh: không có lỗi Critical hay High |
| Migration | Không có, không file nào trong `database/`, nên merge xong không phải chạy `db-migrate` |
| Cờ | `Trips__Enabled` mặc định tắt; chưa đổi biến nào trên Railway |

## Việc tiếp theo

1. Chờ CI xanh. Nếu đỏ, xem log job `test` của PR.
2. Một member review rồi merge.
3. Sau merge và deploy: **hỏi Trúc trước khi bật `Trips__Enabled`**, chạy UAT, đo thời gian tạo chuyến trên Railway (Mobile bỏ chờ sau 30 giây), đo xong tắt cờ. Kịch bản UAT nằm ngoài repo (`Handoff/UC-10-BE2-kich-ban-UAT.md` trên máy Trúc), hỏi Trúc để lấy.
4. **Không bật cờ cho người dùng thật trước BE 3 và BE 4.**
5. BE 3 cần làm (spec mục 5.3 và 9):
   - Sửa, làm lại, thêm điểm, đổi lộ trình một ngày phải loại điểm đang dùng ở ngày khác. Hiện **chưa loại** (đã thấy trên SQL: làm lại Ngày 1 lấy đúng điểm của Ngày 2).
   - Chấp nhận một ngày thì chấp nhận cả chuyến. Hiện chỉ chấp nhận ngày đó.
   - Dùng một khóa chung mức chuyến cho các thao tác ghi.
   - Khách tự xóa điểm bắt buộc thì cập nhật `Trips.mandatory_poi_ids_json`, để điểm đó không hiện là "chưa xếp được".

## Code nằm ở đâu

| Phần | Vị trí |
| --- | --- |
| Tạo chuyến (ba pha, giữ chỗ, lưu) | `Application/Features/Trips/Create` |
| Chia ngày, chia điểm, ngân sách ngày | `Application/Features/Trips/Planning` |
| Đọc chuyến | `Application/Features/Trips/Get` |
| Điểm về của một ngày | `Application/Features/Trips/Common/TripDayEnd.cs` |
| Xếp một ngày (dùng chung với lịch một ngày) | `Application/Features/Scheduling/Planning/DayPlanner.cs` |
| Gộp danh sách `groupTrips` | `Application/Features/Itineraries/List` |
| Test | `tests/*/Features/Trips`, `tests/TripMate.Api.IntegrationTests/Trips` |

## Kết quả test

Máy dev, SQL Server cục bộ. CI trên PR là căn cứ cuối.

| Commit | Bộ test | Pass | Fail | Skip |
| --- | --- | --- | --- | --- |
| `22c07ad8` (Release) | CandidatePoolReplay | 13 | 0 | 0 |
| `22c07ad8` (Release) | Infrastructure.UnitTests | 1513 | 0 | 5 |
| `22c07ad8` (Release) | Application.UnitTests | 8209 | 0 | 0 |
| `22c07ad8` (Release) | Api.IntegrationTests: Trips, Itineraries, Scheduling | 174 | 0 | 9 |
| `a8212afc` (Release) | Api.IntegrationTests toàn bộ | 2577 | 0 | 42 |
| `4b12539a` (Debug) | Application `Features.Trips` | 91 | 0 | 0 |
| `4b12539a` (Debug) | Api.IntegrationTests `Trips` | 12 | 0 | 0 |
| `54547c58` (mốc trước khi sửa) | Replay 13, Infrastructure 1513 (5 skip), Application 8119; Api chưa chạy xong | | 0 | |

- Phần lớn test mới được viết cùng lúc với code, **không chạy bước RED riêng** (thiếu thời gian vì lịch mất điện). Hai bản sửa sau cùng có RED rồi GREEN.
- Chạy test trên máy dev sẽ ghi đè vài file JSON trong `tests/.../Features/Scheduling/Golden`; không commit, khôi phục bằng `git checkout -- tests/TripMate.Application.UnitTests/Features/Scheduling/Golden`.
- `dotnet format --verify-no-changes` trên Windows báo 13 lỗi xuống dòng ở 3 file (`ItineraryVersionService.cs`, `GetItineraryDetailQueryHandler.cs`, `CreateSchedulingRequestCommandHandler.cs`), đều ở dòng cũ có sẵn; CI Linux là căn cứ.

## Lỗi đã sửa sau khi xong 10 task

- Khóa giữ chỗ 60 giây có thể hết trước lần gia hạn đầu tiên (AI xếp hạng + bảng chia lại + xếp thử), khách nhận 503 "đang được tạo bởi yêu cầu khác" dù không có ai. Nay gia hạn thêm sau khi xếp hạng. Test: `Create_SlowRankingAndRebalance_KeepsTheLease`.
- Điểm kết thúc bị ngừng hoạt động trong lúc đang tạo vẫn được lưu. Nay từ chối lưu. Test: `Create_EndPlaceDeactivatedWhilePlanning_DoesNotSave`.

## Lỗi Low của review còn để nguyên

| Lỗi | Lý do |
| --- | --- |
| Lỗi ngắn hạn của một ngày có thể bị lưu thành `Failed` | Không xảy ra: bộ xếp chỉ trả `ConstraintsInfeasible` hoặc `GenerationTimedOut`, lỗi Mapbox là exception và được xử lý riêng |
| Gửi lại cùng key nhưng viết số khác (`500000.0` thay `500000`) bị 409 | Client gửi lại đúng body cũ. Nếu muốn, chuẩn hóa số thập phân trước khi băm |
| `GET /trips/{id}` của người khác trả 403, không tồn tại trả 404 | Theo hợp đồng API; đổi nếu team muốn 404 cho cả hai |

## Chỗ nên soi khi review

1. Lúc chờ một request khác cùng key, `CreateTripCommandHandler` mở lại giao dịch giữ chỗ mỗi 100 ms (API một ngày chỉ đọc không khóa). Đúng nhưng tốn khóa hơn.
2. Tạo chuyến chưa có kiểm tra snapshot hash như lịch một ngày; lúc lưu chỉ kiểm tra POI đã dùng còn `Active`.
3. Dòng gộp `groupTrips=true` được sắp xếp theo ngày đại diện, không theo trạng thái gộp.
4. `GET /trips/{id}` tính "đã đi hết" theo mọi phiên của lịch (như chi tiết lịch); danh sách chỉ tính phiên của chính người xem (như danh sách cũ).
5. Đổi tuyến trên ngày của chuyến chưa có test riêng (dùng chung `TripDayEnd` và giữ nguyên request của ngày); sửa điểm, làm lại, chấp nhận trên ngày cuối đã có test SQL.
6. Test SQL "lưu lỗi ở ngày 2" tạo sẵn một request trùng `DayKey` để làm hỏng giao dịch; API trả lỗi 500 trong tình huống này.
7. Ít danh mục địa điểm thì giới hạn đa dạng làm ngày có điểm tự chọn hay báo `itinerary.no_alternative` khi làm lại (lịch một ngày cũng vậy).

## Quyết định khác kế hoạch

| Quyết định | Lý do | Nếu sai thì |
| --- | --- | --- |
| `DayPlanner` nằm ở `Scheduling/Planning`, không ở `Scheduling/Common` | `Common` nằm trong hash của báo cáo so sánh solver đã commit, thêm file ở đó làm đỏ test | Chuyển một file |
| Chia lại điểm chọn dùng một bảng Mapbox chung; trên 24 điểm (chọn + điểm đầu/cuối) thì bỏ bước chia lại | Giữ ≤ 3.000 element mỗi chuyến | Chuyến khoảng 22 điểm chọn trở lên có ngày vượt giờ thay vì được chuyển điểm |
| Khi không có điểm gợi ý nào, mỗi ngày giữ ít nhất 1 điểm chọn | Thành bản nháp vượt giờ thay vì báo lỗi | Thêm một ngày vượt giờ |
| Điểm kết thúc chuyến không được gợi ý làm điểm tham quan | Tránh vừa ghé vừa về cùng một chỗ | Bớt một gợi ý |
| `lodgingPoiId` không tồn tại bị từ chối trước khi giữ chỗ | `Trips.lodging_poi_id` có khóa ngoại | Lần gọi đó không được lưu để trả lại |
