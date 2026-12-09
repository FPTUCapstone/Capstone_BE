# TM-247: Nhắc khởi hành và nhắc đánh giá cho booking tour (in-app), phần BE

Trạng thái: APPROVED bởi Mai Nguyễn Tiến Đạt, 09/12/2026. SRS không có UC cho việc này; giá trị dưới đây là đề xuất đã được duyệt.

## Hiện trạng
BE chưa có nhắc khởi hành hay nhắc đánh giá. Mẫu dùng lại: `BalancePaymentLifecycleProcessor` và `BalancePaymentLifecycleBackgroundService`. BR-91/BR-92: đánh giá chỉ sau khi chuyến hoàn thành, mỗi booking một đánh giá. BR-95 là hạn sửa đánh giá 7 ngày, không phải hạn gửi.

## Phạm vi (v1)
| Thông số | Giá trị |
|---|---|
| Nhắc khởi hành | 1 lần khi `TourSchedule.StartAtUtc` còn trong 24 giờ tới (và chưa tới giờ), booking `Confirmed` |
| Nhắc đánh giá | 1 lần khi booking `Completed` và `TourSchedule.EndAtUtc` đã qua ≥ 24 giờ, chưa có `TripReview` cho booking, chưa quá 14 ngày. Không nhắc lại |
| Phạm vi | Chỉ booking tour |
| Kênh | In-app (`Notifications`, `Channel=InApp`). Không email. Push để giai đoạn sau (chung `AlertDeliveryQueue` với TM-234) |
| Chống trùng | Kiểm tra `Notifications` theo (Type, RelatedEntityType=`Booking`, RelatedEntityId) trong transaction serializable của từng booking. Không đổi schema |
| Loại thông báo | `TripDepartureReminder`, `TripReviewReminder` |
| Cấu hình | `TripReminders:*`, `Enabled` mặc định **false**, quét 15 phút, lô 100 |
| Giờ hiển thị | Asia/Ho_Chi_Minh (UTC+7) |

Ghi chú: `Booking` không có thời điểm hoàn thành, nên "24 giờ sau khi chuyến kết thúc" tính từ `TourSchedule.EndAtUtc`.

Nội dung (tiếng Việt):
- Khởi hành: "Chuyến đi sắp khởi hành" / "Tour {tên tour} của đơn {mã đơn} khởi hành lúc {HH:mm} ngày {dd/MM/yyyy} (giờ Việt Nam). Mở vé QR trong mục Chuyến đi của tôi để check-in."
- Đánh giá: "Bạn thấy chuyến đi thế nào?" / "Chuyến {tên tour} đã kết thúc. Chia sẻ đánh giá để giúp du khách khác chọn tour phù hợp."

## Ngoài phạm vi
Push, email, lịch trình tự lập (đã có kiểm tra tối trước TM-234), nhắc lại đánh giá, mã MSG theo SRS. FE/Mobile đã điều hướng thông báo `Booking` tới vé/lịch sử chuyến đi nên không cần sửa.

## Tiêu chí nghiệm thu
Đúng 1 thông báo mỗi mốc, chạy lại không trùng; không gửi với PendingPayment/DepositPaid/Cancelled/Expired/Interrupted; đã đánh giá hoặc quá 14 ngày thì không nhắc đánh giá; cờ tắt không gửi gì; mỗi Traveler nhận thông báo của mình; `BatchSize` giới hạn mỗi lượt quét; options sai bị từ chối khi khởi động.
