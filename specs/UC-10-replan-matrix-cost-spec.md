# UC-10: giảm số element Mapbox khi xếp lại lịch

Trạng thái: **đã duyệt** (13/12/2026). Phạm vi: Backend. Web, Mobile, database và contract API không đổi.

## Mục đích

Một lần xếp lại đang tốn gấp đôi một lần tạo lịch. Giảm xuống trước khi làm chuyến nhiều ngày (1b), vì 4 ngày sẽ
nhân con số này lên.

## Số đo (production, 13/12, lịch 2 điểm chọn)

| Thao tác | Request | Element |
| --- | --- | --- |
| Tạo lịch | 7 | 2.664 |
| Xếp lại, rút số phút một điểm | 12 | 5.296 |

## Nguyên nhân

`ItineraryVersionService.BuildEvaluationContextAsync` đưa tối đa 40 địa điểm ứng viên vào bộ xếp theo thứ tự cố định,
và bộ xếp xin Mapbox bảng cho tất cả. Bộ xếp này chỉ dùng điểm xuất phát, các điểm trong lịch, điểm về và những ứng
viên có thể làm điểm nghỉ.

Một lần xếp lại có rút giờ xây ngữ cảnh hai lần, nên lấy hai bảng 42 điểm: một lần xếp các điểm của khách, một lần
chèn điểm "Mới".

## Cách làm

| Cách | Được | Mất |
| --- | --- | --- |
| **Chỉ đưa vào ngữ cảnh các điểm có thể dùng (chọn)** | Sửa một chỗ, lịch xếp ra như cũ | Không giảm phần tạo lịch |
| Cắt bảng ngay trong bộ xếp thứ tự cố định | Áp dụng cho mọi nơi gọi | Tạo lịch đang dùng lại bảng đầy đủ, cắt ở đó sẽ sinh thêm lần gọi Mapbox |
| Giảm số ứng viên tối đa (40) | Rẻ hơn ở mọi thao tác | Ít lựa chọn hơn, lịch kém đi |

## Hành vi

Ngữ cảnh đánh giá giữ, từ danh sách ứng viên đã giới hạn như hiện nay:

- các điểm trong mọi phương án đang đánh giá và điểm bắt buộc;
- những ứng viên đủ điều kiện làm điểm nghỉ (`ItineraryScheduleEvaluator.IsQualifiedRestCandidate`).

Các ứng viên còn lại bị bỏ. Lọc **sau** bước giới hạn ứng viên, để tập điểm nghỉ được xét giống hệt hiện nay.

Khi chèn điểm "Mới", các điểm dọc đường được xét đã nằm trong danh sách điểm của ngữ cảnh đó, nên một bảng được
dùng cho mọi lần thử như hiện nay.

Gợi ý thêm điểm và đổi lộ trình khi đang đi dùng chung ngữ cảnh này nên được lợi cùng.

## Phải giữ nguyên

- Thứ tự điểm, giờ đến, giờ đi, điểm nghỉ, điểm "Mới", cảnh báo vượt giờ, mã lỗi.
- Tạo lịch và xem trước không đổi số lần gọi Mapbox.

Hai khác biệt có thể xảy ra, chấp nhận:

- Phương tiện chỉ dựa vào tuyến đã lưu: trước đây có thể báo thiếu tuyến vì một địa điểm không liên quan, nay không.
- Khi hai điểm của khách không có đường tới nhau, điểm nào bị báo trước có thể khác, vì không còn các ứng viên thừa.

## Kiểm chứng

Unit test ở `TripMate.Application.UnitTests`, dùng route provider ghi lại các điểm được xin:

- Xếp lại: bảng chỉ có xuất phát, các điểm trong lịch, điểm nghỉ đủ điều kiện và điểm về.
- Chèn điểm "Mới": bảng thêm đúng các điểm dọc đường, và mọi lần thử dùng chung một lần gọi.
- Lịch cần điểm nghỉ vẫn chèn được điểm nghỉ như trước.
- Toàn bộ test hiện có về xếp lại, gợi ý và đổi lộ trình vẫn qua.

## Đo sau khi deploy

Chạy lại kịch bản trên bằng tài khoản test, đọc log `Mapbox matrix call`, so với 5.296.

Ước tính từ code: khoảng **600 đến 1.200 element** cho kịch bản đó, tùy số điểm nghỉ trong vùng tìm kiếm (bảng quá 25
điểm phải tách thành nhiều request).

## Ngoài phạm vi

Giảm chi phí tạo lịch, gộp hai bảng của một lần xếp lại thành một, cache ma trận giữa các request, hạ giới hạn
preview, che tọa độ trong log URL Mapbox.