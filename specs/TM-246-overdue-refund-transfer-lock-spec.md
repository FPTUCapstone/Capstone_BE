# TM-246: Cảnh báo, chặn booking mới và khoá Tour Operator khi quá hạn chuyển tiền hoàn (BR-216, BR-217), phần BE

Trạng thái: APPROVED bởi Mai Nguyễn Tiến Đạt, 11/12/2026 (Q1–Q3 theo đề xuất). Thay phần nghiệp vụ của `TM-246-operator-debt-warning-spec.md`, vốn dựa trên BR-189 (đã nghỉ 29/11/2026).

## Căn cứ
Report 3 trên Drive, bản đọc ngày 10/12/2026; UC-27, UC-42, UC-47, UC-48.
- BR-216: Operator có khoản chuyển tiền hoàn quá hạn 72 giờ không nhận được booking mới cho tới khi khoản đó được báo chuyển **và xác nhận**.
- BR-217: quá hạn là không báo chuyển trong 72 giờ từ khi vào `AwaitingTransfer`. Từ 3 khoản quá hạn trong 90 ngày thì tự khoá. Chỉ Administrator mở khoá, sau khi xử lý xong mọi khoản quá hạn, có ghi lý do.

## Hiện trạng (`c0d44a2d`)
- `DirectRefundDeadlineProcessor` chỉ bật `IsOverdueFlag`; không chặn booking, không khoá.
- `DailyPayoutRunProcessor` vẫn khoá theo BR-189 (nợ quá 15 ngày). API và banner cảnh báo theo luật này.
- Production 11/12: 0 khoản nợ mở, 0 tài khoản bị khoá theo BR-189; 1 Operator (user 452) có 4 khoản hoàn quá hạn.

## Định nghĩa
- Khoản quá hạn: `IsOverdueFlag = true`, hoặc `Status = AwaitingTransfer` và `TransferDeadlineAtUtc < now`.
- Chưa giải quyết: khoản quá hạn có `Status != Completed`.
- Đếm 90 ngày: khoản quá hạn có `TransferDeadlineAtUtc` trong 90 ngày gần nhất, kể cả đã hoàn tất.

## Phạm vi
1. **Chặn booking mới (BR-216).** Báo giá và tạo booking trả `tour_booking.operator_bookings_suspended` (409) khi Operator của tour còn khoản chưa giải quyết. Kiểm trong transaction tạo booking. Booking đã tạo và việc thanh toán của nó không bị ảnh hưởng.
2. **Tự khoá (BR-217).** Job quá hạn chạy mỗi giờ khoá Operator có từ 3 khoản trong 90 ngày: thu hồi phiên, ghi audit, thông báo cho Operator và Administrator. Chạy lại không khoá hay thông báo trùng.
3. **Mở khoá.** Tài khoản bị khoá theo BR-217 chỉ Administrator mở được, khi không còn khoản chưa giải quyết.
4. **Bỏ khoá theo BR-189.** Gỡ khoá 15 ngày trong job đối soát. Việc ghi và cấn trừ `TourOperatorDebt` giữ nguyên.
5. **API cảnh báo.** `GET /api/v1/operator/direct-refunds/overdue-summary`, chỉ cho Operator đang đăng nhập: số khoản chưa giải quyết, số khoản trong 90 ngày, ngưỡng khoá, booking mới có đang bị chặn, hạn gần nhất. Web đổi banner sang API này. API nợ cũ giữ tới khi Web đã chuyển, rồi gỡ.

## Điểm SRS không nêu, đã duyệt
- **Q1. Khi nào hết chặn booking.** BR-216 ghi "reported and confirmed", luồng UC-42 6.a1 ghi "until the transfer is reported". Quyết định: theo BR-216: hết chặn khi hồ sơ `Completed`.
- **Q2. Sau khi được mở khoá.** 3 khoản cũ vẫn nằm trong 90 ngày nên job sẽ khoá lại ngay. Quyết định: chỉ đếm khoản có hạn sau lần mở khoá gần nhất.
- **Q3. Khoản quá hạn trước khi phát hành.** Quyết định: cấu hình `OverdueTransferLock:CountFromUtc`, chỉ đếm **để khoá** các khoản có hạn từ mốc này. Chặn booking áp dụng cho mọi khoản.

## Ngoài phạm vi
BR-218 (hoá đơn hoa hồng), BR-221 (nhắc sau 24 giờ), khiếu nại UC-81, Mobile. Không đổi schema.

Giới hạn: khi Administrator mở lại hồ sơ tranh chấp, hệ thống hiện xoá cờ quá hạn, nên lần quá hạn trước đó không được đếm.

## Tiêu chí nghiệm thu
- Báo giá và tạo booking bị chặn khi có 1 khoản quá hạn; được lại khi hồ sơ `Completed`; Operator khác không bị ảnh hưởng.
- 2 khoản không khoá; 3 khoản khoá; khoản ngoài 90 ngày, trước `CountFromUtc` hoặc trước lần mở khoá gần nhất không tính.
- Staff mở khoá bị từ chối; Administrator bị từ chối khi còn khoản chưa giải quyết, được khi đã xong.
- Nợ quá 15 ngày không còn khoá tài khoản.
- API: 200 đúng số liệu của chính mình, 401, 403.
- `dotnet build`, `dotnet test`, `dotnet format --verify-no-changes` PASS.
