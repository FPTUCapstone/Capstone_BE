# UC-10: log số element Mapbox Matrix

Trạng thái: **đã duyệt** (13/12/2026). Phạm vi: Backend. Web, Mobile, database và contract API không đổi.

## Mục đích

Có số đo thật để trả lời câu hỏi chi phí Mapbox (câu 3, phương án a). Số hiện có chỉ là ước tính từ code.

## Hiện trạng

Mọi lần backend gọi Mapbox Matrix đều đi qua `MapboxRouteDurationProvider`. Một lần gọi có tối đa 25 điểm; nhiều hơn
thì tách thành nhiều lần gọi song song. `CatalogRouteDurationProvider` đứng trước và không gọi Mapbox khi đã có đủ
tuyến do Staff nhập. Hiện chưa có log nào cho biết đã gọi bao nhiêu element.

## Cách làm

| Cách | Được | Mất |
| --- | --- | --- |
| **Một dòng log cho mỗi lần gọi (chọn)** | Ít code, không migration, biết thao tác nào tốn | Phải đọc và cộng từ log |
| Lưu vào bảng trong database | Truy vấn lâu dài | Cần migration, quá mức cho việc đo |
| Chỉ xem trang Statistics của Mapbox | Không phải viết code | Không biết từng thao tác tốn bao nhiêu |

## Hành vi

Sau mỗi request đã gửi tới Mapbox, kể cả khi lỗi hoặc bị hủy, backend ghi một dòng mức `Information`:

| Trường | Nội dung |
| --- | --- |
| `Elements` | Số điểm của request đó bình phương (điểm đi × điểm đến) |
| `Points` | Số điểm của request đó |
| `Profile` | `driving` hoặc `walking` |
| `Operation` | Method và route template của API đang xử lý, ví dụ `POST .../scheduling-requests`; `background` nếu không có HTTP request |
| `RequestId` | Định danh của HTTP request, để cộng các lần gọi của cùng một thao tác; `-` nếu chạy nền |
| `Succeeded` | `true` khi nhận được câu trả lời hợp lệ |

- Câu log bắt đầu bằng `Mapbox matrix call` để lọc.
- Không ghi token, URL, tọa độ, tên địa điểm hay thông tin người dùng.
- Không gọi Mapbox (đủ tuyến trong catalog, lỗi cấu hình) thì không ghi.
- Kết quả xếp lịch, timeout, cách báo lỗi giữ nguyên. Lỗi khi lấy thông tin để ghi log không được làm hỏng request.

## Kiểm chứng

Unit test ở `TripMate.Infrastructure.UnitTests`:

- Một lần gọi n điểm ghi một dòng với `Elements = n²`.
- 42 điểm ghi 6 dòng, đúng số element của từng request.
- `Operation` và `RequestId` lấy từ HTTP request; không có request thì là `background` và `-`.
- Gọi lỗi vẫn ghi một dòng với `Succeeded = false`, và lỗi trả ra như cũ.
- Dòng log không chứa token hay tọa độ.

## Đo sau khi deploy

Chạy trên production bằng tài khoản test: xem trước (preview), tạo lịch, xếp lại, mỗi thao tác với ít điểm và nhiều
điểm. Lọc log Railway theo `Mapbox matrix call`, cộng theo `RequestId`, ghi bảng kết quả vào file tiến độ và đối chiếu
tổng với trang Statistics của Mapbox.

## Giới hạn

- Chỉ đo Matrix gọi từ backend. Bản đồ và Directions mà Web, Mobile gọi trực tiếp không nằm trong số này.
- Cách Mapbox tính element (gồm cả cặp một điểm với chính nó) là giả định, cần đối chiếu với trang giá và Statistics.

## Ngoài phạm vi

Hạ giới hạn preview (câu 3b), token riêng cho dev (câu 3c), cache ma trận, giảm số element.