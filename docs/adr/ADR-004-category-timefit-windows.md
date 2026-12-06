# ADR-004: Khung giờ tốt/tránh theo danh mục trong TimeFit của CSP (UC-10)

- **Trạng thái:** Được product owner chấp thuận (Accepted)
- **Ngày:** 2026-12-05
- **Tác giả:** UC-10 scheduling (phuctv)
- **Liên quan:** [ADR-002](ADR-002-weighted-utility-production-objective.md),
  [ADR-003](ADR-003-diversity-cap-constraint.md),
  `specs/UC-10-diversity-cap-spec.md`

---

## 1. Ngữ cảnh

Hệ số phù hợp thời gian (`RealTimeFitProvider`) trước đây áp dụng khung giờ chung cho mọi điểm ngoài trời:

- Sáng mát `06:00–09:30` (`1.10`)
- Trưa nắng `11:00–16:00` (`0.70` ngoài trời, `0.85` hỗn hợp)
- Khoảng `09:30–11:00` trung tính (`1.0`)

Do đó bộ giải CSP vẫn xếp lượt đi biển 2 giờ vào `09:00–11:00` hoặc `13:00–15:00` — khung giờ nắng gắt không ai tắm biển ở Đà Nẵng. Thử nghiệm chỉ dời mốc bắt đầu trưa nắng sang `09:30` bằng cấu hình không giải quyết được vấn đề (4 hàng trong ma trận chuyển biển từ `08:10` sang `09:08`, 2 hàng đẩy sang `13:12–15:16`), vì mức phạt mềm tỉ lệ theo phần trùng khiến một lượt biển 120 phút khó tránh phạt ở mọi khung giờ nếu không có khung ưu tiên/tránh riêng theo danh mục.

---

## 2. Quyết định

Giữ nguyên bộ giải CSP và công thức nhân `1 + (f − 1) × overlap_ratio` kẹp trong `[0.2, 1.5]`; chỉ bổ sung **bảng khung giờ theo danh mục chuẩn** (`SchedulingGeneration:TimeFit:CategoryProfiles`):

| Danh mục chuẩn (`PoiCategoryNames`) | Khung giờ tốt (`1.15`) | Khung giờ tránh |
|---|---|---|
| `Beach` | `05:00–08:30`, `15:30–18:00` | `09:00–15:00`, hệ số `0.30` |
| `Nature`, `Natural attraction` | `06:00–10:00`, `15:00–17:30` | `11:00–15:00`, hệ số `0.70` |
| `Relaxation` | `06:00–09:00`, `16:00–21:00` | `11:00–15:00`, hệ số `0.70` |
| `Architecture` | `06:00–09:00`, `18:00–22:00` | `11:00–15:00`, hệ số `0.70` |

1. **Phạm vi áp dụng:** Chỉ áp dụng cho POI `IndoorOutdoorType.Outdoor` có danh mục nằm trong `CategoryProfiles` (tra cứu qua `PoiCategoryNames.NormalizeToCanonical`, không dùng chuỗi cứng). POI `Indoor`/`Mixed` (ví dụ Động Âm Phủ) và các danh mục không có profile (`Heritage`, `History`, `Museum`, `Shopping`, `Adventure`, `Food & Drink`, danh mục cũ) giữ nguyên luật chung R1–R6.
2. **Không cộng dồn thưởng:** Với POI có profile, các khung giờ của profile **thay thế** R1 (bình minh), R2 (sáng mát), R3 (trưa nắng) và R4 (hoàng hôn) để tránh nhân đôi thưởng (ví dụ biển lúc hoàng hôn nhận `1.15`, không phải `1.15 × 1.20`). Luật R6 (thiên nhiên ngoài trời ban đêm `0.30`) giữ nguyên.
3. **Kiểm tra hợp lệ lúc khởi động:** `TimeFitOptionsValidator` kiểm tra mọi khung giờ phải có thời gian hợp lệ (`TimeOnly`), `Start < End`, và `Factor` hữu hạn `> 0`; vi phạm làm ứng dụng lỗi ngay khi khởi động (`ValidateOnStart`). Giá trị mặc định trong `TimeFitOptions.DefaultCategoryProfiles` trùng khớp `appsettings.json`.
4. **Cận trên nhánh-cận (Branch-and-Bound):** `MaxFactor` và `MaxFactorFrom` tính tích mọi khung có `Factor > 1.0` (kẹp tối đa `1.5`) trực tiếp từ danh sách cửa sổ đã sinh của node, đảm bảo luôn là cận trên hợp lệ (`>= Factor(start, end)`) và đơn điệu không tăng theo thời gian.

---

## 3. Hệ quả và phạm vi loại trừ

- **Tích cực:** Biển không còn bị tự động xếp vào `09:00–15:00`; các công viên, điểm thiên nhiên và cầu ngoài trời ưu tiên sáng sớm và chiều tối mát thay vì giữa trưa.
- **Đánh đổi:** Ở các chuyến đi 8 giờ bắt đầu lúc `08:00` (`08:00–16:00`), lượt đi biển 120 phút không thể nằm ngoài `09:00–15:00` nên sẽ được bỏ qua khi là điểm tùy chọn, hoặc chỉ còn phần trùng tối thiểu khi du khách chọn biển là điểm bắt buộc.
- **Ngoài phạm vi:** Không thay đổi trọng số điểm cá nhân hóa, giới hạn C7, hệ số `γ`, logic bữa ăn, migration DB hay ứng dụng Web/Mobile; không thêm luật chợ đêm vì giờ mở cửa đã tự ràng buộc.
