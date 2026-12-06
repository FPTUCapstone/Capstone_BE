# ADR-003: Ràng buộc cứng C7 giới hạn số điểm cùng nhóm đa dạng và thang dự phòng

- **Trạng thái:** Được product owner và developer chấp thuận (Accepted)
- **Ngày:** 2026-12-04
- **Tác giả:** UC-10 scheduling (phuctv)
- **Liên quan:** [ADR-001](ADR-001-objective-kernel-interface.md),
  [ADR-002](ADR-002-weighted-utility-production-objective.md),
  `specs/UC-10-diversity-cap-spec.md`

---

## 1. Ngữ cảnh

Sau khi chuyển hàm mục tiêu production sang `WeightedUtility` (ADR-002, 2026-11-11) và bổ sung dữ liệu POI thực tế tại
Đà Nẵng, lịch trình tự sinh bị lặp cùng một loại địa điểm (ví dụ 3 điểm liên tiếp trong nhóm `Culture & Museum`: hai chùa
và một bảo tàng, hoặc một bãi biển kèm hai công viên).

Nguyên nhân gốc nằm ở thiết kế, không phải lỗi lập trình:

1. **Chênh lệch điểm gốc (base score):** `PersonalizationFeatureBuilder` tính `TagAffinity = min(1, matchingTags/3)` và
   loại trừ tag trùng tên danh mục. Các điểm `Culture` như chùa thường mang nhiều tag (`heritage`, `history`, `culture`)
   nên đạt base ~0,8, trong khi bãi biển hoặc công viên thường chỉ đạt ~0,45.
2. **Chiết khấu mềm `γ^k` không đủ chặn lặp:** Với `GammaLoved = 0.9`, điểm hữu ích của điểm thứ 2 đến thứ 5 cùng nhóm
   là 0,72 → 0,65 → 0,58 → 0,52, vẫn cao hơn lựa chọn nhóm khác ở mức ~0,45.
3. **Không có giới hạn cứng cho nhóm đa dạng:** Bộ ràng buộc C1–C6 chỉ kiểm tra trùng POI, giờ mở cửa, di chuyển, ngân
   sách, kịp về đích và đủ điểm bắt buộc. Chế độ rollback `Lexicographic` hoàn toàn không có cơ chế đa dạng.

---

## 2. Quyết định

1. **Thêm ràng buộc cứng C7 cho số điểm tự chọn theo nhóm đa dạng:**
   - Sử dụng trực tiếp ánh xạ nhóm hiện có từ `PoiCategoryNames.GetDiversityGroup` (`Culture & Museum`,
     `Nature & Natural attraction`, và từng danh mục chuẩn độc lập; `General` không áp giới hạn tương tự cơ chế miễn `γ`).
   - Giới hạn cá nhân hóa:
     - **Tối đa 2 điểm tự chọn** cho nhóm du khách yêu thích (có bất kỳ danh mục chuẩn nào của nhóm nằm trong
       `LovedCategories`).
     - **Tối đa 1 điểm tự chọn** cho các nhóm còn lại.
   - **Miễn trừ:** điểm bắt buộc (du khách tự chọn hoặc tự thêm), `Food & Drink` (`IsFood`), và điểm nghỉ
     (`IsRestStop`) không tính vào C7 và không bị C7 chặn.
   - **Áp dụng cho cả hai chế độ hàm mục tiêu (`WeightedUtility` và `Lexicographic`):** dữ liệu nhóm đa dạng được đặt
     trong `RoutingContext` dùng chung, không làm `Lexicographic` phụ thuộc `WeightedRequestInputs`.
   - **Cắt nhánh sớm và đồng bộ đầu vào/đầu ra:** kiểm tra C7 tại thời điểm gán biến, loại sớm khỏi miền con trong
     `ForwardCheck`, ràng buộc `GreedyWeightedIncumbent`, loại incumbent ban đầu / kết quả `Polish` / ứng viên chọn cuối
     vi phạm C7, và đảm bảo `TimeLimitFallback` không trả lịch vi phạm ở mức hiện tại.
2. **Thang dự phòng (fallback ladder) để C7 không bao giờ gây lịch rỗng:**
   - `Personalized` (yêu thích = 2, khác = 1) → `Relaxed` (mọi nhóm +1: yêu thích = 3, khác = 2) → `Off` (tắt C7).
   - Chuyển nấc tiếp theo khi nấc hiện tại không có lịch khả thi, hoặc chỉ có 0 điểm tùy chọn trong khi C7 đã cắt bớt ứng
     viên tùy chọn.
   - Các lần chạy dự phòng dùng chung ngân sách `MaxNodes` / `WeightedMaxNodes` và `TimeLimitMilliseconds` còn lại, tương
     tự cách chạy mô hình nới lỏng thời gian nghỉ.
   - Ghi mức thực tế vào `CspStatistics.DiversityCapLevel`, `SchedulingProvenance.DiversityCapLevel` và tag chẩn đoán
     `csp.diversity_cap_level` (không thêm cột DB).
3. **Hiệu chỉnh phụ trợ trong cấu hình:**
   - Giảm `GammaLoved` từ `0.9` xuống `0.75` (giữ `GammaDefault = 0.7`) để làm mượt sự ưu tiên ngay bên trong giới hạn 2
     điểm của nhóm yêu thích.
   - Mở rộng khung giờ tránh nắng trưa `TimeFit:MiddayEnd` từ `14:30` sang `16:00` (giữ nguyên hệ số ngoài trời `0.70`,
     hỗn hợp `0.85`).

---

## 3. Các lựa chọn đã cân nhắc

### Lựa chọn A: Chỉ giảm mạnh `γ` (ví dụ `GammaLoved = 0.4–0.5`) không thêm ràng buộc cứng
- **Bị loại**, vì:
  - Không đảm bảo biên trên cứng: khi chênh lệch base score lớn (0,85 vs 0,30) hoặc khoảng cách chặng đi lệch nhiều,
    `0,85 × 0,5 = 0,425` vẫn vượt phương án nhóm khác.
  - Phạt quá nặng ở điểm thứ 2 cùng nhóm yêu thích khiến người yêu văn hóa khó nhận được 2 điểm văn hóa xứng đáng.
  - Không có tác dụng ở chế độ rollback `Lexicographic`.

### Lựa chọn B: C7 cứng không có thang dự phòng
- **Bị loại**, vì:
  - Ở vùng dữ liệu thưa hoặc danh mục đơn nhóm (chỉ toàn điểm văn hóa), giới hạn cứng có thể làm lịch bị rỗng hoặc mất
    hết điểm tùy chọn trong trường hợp tuyến đi phụ thuộc nhiều điểm cùng nhóm.
  - Thang `Personalized → Relaxed → Off` bảo toàn trải nghiệm đa dạng ở trường hợp thường và giữ tính khả thi ở vùng
    dữ liệu đơn điệu.

### Lựa chọn C: Tách thêm danh mục con (chùa vs bảo tàng) hoặc đổi công thức AI ranking
- **Bị loại** khỏi phạm vi đợt này: tốn migration dữ liệu danh mục và huấn luyện/đánh giá lại AI, trong khi C7 +
  `GammaLoved = 0.75` giải quyết trực tiếp bài toán ở tầng CSP không cần migration hay sửa client.

---

## 4. Hệ quả và rủi ro chấp nhận

- **Tích cực:**
  - Chặn triệt để lịch lặp 3+ điểm cùng nhóm tự chọn ở mức `Personalized`, cả trong `WeightedUtility` lẫn `Lexicographic`.
  - `ForwardCheck` loại sớm toàn bộ ứng viên cùng nhóm đã chạm trần giúp thu hẹp cây tìm kiếm, giữ chi phí nhánh thấp và
    cận trên Branch-and-Bound vẫn hợp lệ (admissible).
  - Du khách vẫn tự thêm được điểm thứ 3 cùng nhóm vì điểm do người dùng thêm là điểm bắt buộc.
- **Đánh đổi:**
  - Ở khu vực thưa chỉ có một vài loại hình POI, lịch có thể ít điểm hơn trước khi bị chặn bởi trần nhóm (được theo dõi
    qua tỷ lệ lịch 0–1 điểm trong benchmark).
  - Giá trị hàm mục tiêu `J` trung bình có thể giảm nhẹ vì solver đổi điểm lặp thứ 3 cùng nhóm có điểm gốc cao lấy điểm
    khác nhóm có điểm gốc thấp hơn — đúng mục tiêu đa dạng hóa.
  - Không lưu `DiversityCapLevel` xuống bảng `planning.Itineraries` trong đợt này (theo D5 không migration); mức áp dụng
    có sẵn trong `CspStatistics`, `GeneratedItineraryPlan.Provenance` và telemetry `SchedulingSolverOutcome`.

---

## 5. Phụ lục cập nhật (2026-12-05): Trần theo từng nhóm cho bộ phân loại 10 danh mục POI

Kết quả thử nghiệm cấu hình phạt lặp `γ` thuần (`0.9/0.7`, `0.75/0.6`, `0.6/0.5`) trên DB taxonomy mới
`TripMate_NewTaxonomy_20261205` cho thấy các trường hợp biên như bán kính 2 km (2 chùa) và hồ sơ chỉ chọn `Nature`
(2 cầu) không thể chặn triệt để bằng hệ số `γ`. Các điều chỉnh chốt ngày 2026-12-05:

1. **Đưa giới hạn C7 ra cấu hình `SchedulingGeneration:DiversityCaps` (D1):**
   - Mặc định `DefaultLoved = 2`, `DefaultOther = 1`; ghi đè riêng `Heritage`, `Beach`, `Relaxation` ở mức tối đa `1`
     kể cả khi nằm trong sở thích du khách (`Loved = 1`, `Other = 1`).
   - `SchedulingGenerationOptionsValidator` kiểm tra mọi giới hạn phải `>= 1` ngay khi khởi động (`ValidateOnStart`).
2. **Điểm bắt buộc tính vào hạn mức nhóm nhưng không bao giờ bị loại (D2):**
   - Hạn mức điểm tự chọn còn lại của mỗi nhóm là `max(0, baseCap + bonus - mandatoryCountInGroup)`. Nhờ vậy, khi du
     khách đã chọn sẵn 2 chùa bắt buộc (`Heritage`), cả 2 điểm đều được giữ nguyên và bộ giải không tự thêm chùa thứ 3.
   - Thang dự phòng `Personalized → Relaxed (+1) → Off` (D3) giữ nguyên để tránh lịch rỗng, và không tự leo thang lên
     `Off` chỉ vì các điểm bắt buộc đã lấp đầy hạn mức của mọi ứng viên tùy chọn.
3. **Cập nhật nhóm đa dạng và ánh xạ sở thích (D4, D5, D6):**
   - `PoiCategoryNames` bổ sung 6 danh mục mới (`Adventure`, `Architecture`, `Heritage`, `History`, `Relaxation`,
     `Shopping`). Các nhóm gộp gồm `Nature` + `Natural attraction`, `Adventure` + `Theme park` + `Water park`, và
     `Culture` + `Museum` (giữ tương thích dữ liệu cũ). `Heritage`, `History`, `Architecture` và `Museum` tách hoàn toàn.
   - Cập nhật `SchedulingGeneration:Personalization:TagToCategory` cho 11 sở thích sang các danh mục mới, đồng thời hạ
     `GammaDefault` từ `0.7` xuống `0.6` (`GammaLoved = 0.75`). Không thay đổi công thức chấm điểm của
     `PersonalizationFeatureBuilder` (D7); giữ `TimeFit:MiddayEnd = 16:00:00` từ bản 2026-12-04.
