# TM-246 (BR-216, BR-217) — plan BE

Spec: `specs/TM-246-overdue-refund-transfer-lock-spec.md` (duyệt 11/12/2026, người dùng cho làm tới PR, gộp bước duyệt plan).

1. Định nghĩa chung `OverdueRefundTransfers` (quá hạn, chưa giải quyết, nhận diện khoá BR-217). Báo chuyển trễ hạn giữ cờ quá hạn.
2. BR-216: chặn báo giá và tạo booking (`tour_booking.operator_bookings_suspended`, 409).
3. BR-217: `OverdueRefundTransferLockProcessor` chạy trong job hoàn tiền trực tiếp mỗi giờ; ngưỡng 3 / 90 ngày; mốc `OverdueTransferLock:CountFromUtc`; bỏ khoản trước lần mở khoá gần nhất.
4. Mở khoá: Staff bị từ chối; Administrator thấy và mở được khi không còn khoản chưa giải quyết.
5. Gỡ khoá BR-189 khỏi job đối soát.
6. `GET /api/v1/operator/direct-refunds/overdue-summary`.

Kiểm tra: `OverdueRefundTransferTests` (17), `OverdueRefundTransferEndpointTests` (SQL Server), cập nhật `DailyPayoutDebtAndAutoLockTests`; build, test, format.
