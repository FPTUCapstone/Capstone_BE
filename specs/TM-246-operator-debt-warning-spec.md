# TM-246: Cảnh báo Tour Operator sắp bị khoá do nợ chưa thu hồi (BR-189), phần BE

Trạng thái: APPROVED bởi Mai Nguyễn Tiến Đạt, 09/12/2026. Nguồn: BR-189, `DailyPayoutAutoLock`, `DailyPayoutEligibilityReader.LoadOperatorsOverdueForAutoLockAsync`.

## Hiện trạng
Khoá tự động khi `TourOperatorDebt.RecoveredAmount < Amount` và `IncurredAtUtc <= now - 15 ngày`. Operator không có API nào xem khoản nợ này.

## Phạm vi
Endpoint chỉ đọc `GET /api/v1/operator/payout-settlements/outstanding-debt` (cùng controller, policy và role `TourOperator` với lịch sử settlement). Không đổi schema, không đổi logic khoá.

Response `OperatorOutstandingDebtDto`:
- `hasOutstandingDebt`: còn ít nhất một khoản nợ chưa thu hồi đủ.
- `outstandingAmountVnd`: tổng `Amount - RecoveredAmount` các khoản còn nợ.
- `oldestIncurredAtUtc`: `IncurredAtUtc` sớm nhất trong các khoản còn nợ.
- `autoLockAtUtc`: `oldestIncurredAtUtc + DailyPayoutAutoLock.UnrecoveredDebtGracePeriod`.
- `daysUntilAutoLock`: số ngày còn lại làm tròn lên, tối thiểu 0.
- Không có nợ: `false`, `0`, các trường còn lại `null`.

Chỉ đọc dữ liệu của chính operator đang đăng nhập. Role khác hoặc chưa đăng nhập: `daily_payout.forbidden` (HTTP 403) / 401.

## Ngoài phạm vi
Đổi BR-189, push/email, trang chi tiết nợ, Mobile. Phần FE (banner dashboard) ở PR riêng của Capstone_FE.

## Tiêu chí nghiệm thu
Unit test: không nợ, nợ mới, đã trả đủ, trả một phần, nhiều khoản (tổng và lấy cũ nhất), làm tròn lên, quá hạn trả 0, không thấy nợ người khác, role khác và ẩn danh bị từ chối. Integration test: 401, 403, 200.
