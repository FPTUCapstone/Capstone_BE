# UC-10 đợt 2 (2a, 2b): nhịp độ, thời lượng tham quan và điểm nổi bật

Trạng thái: **chờ duyệt** (15/12/2026, đã cập nhật theo review độc lập cùng ngày và theo 3 quyết định của chủ dự án ở mục 1.1; mọi điểm review nêu đều được đối chiếu lại với code trước khi sửa). Phạm vi: Backend. Web và Mobile **giữ nguyên giao diện** (mục 8).
Mục ghi **(đề xuất)** là phần người duyệt có thể đổi. Mục ghi **(chưa xác minh)** là điều mình chưa kiểm tra được.
Số liệu database đo trên Azure ngày 15/12/2026, chỉ bằng SELECT. Số liệu code đọc từ `origin/develop` `2e171e95`.

## 1. Vì sao làm

Spec đợt 1 (`specs/UC-10-trip-planning-phase1-spec.md`) đẩy 5 mục sang đợt 2: gợi ý theo phong cách, điểm nổi tiếng, lý do chọn điểm, thời lượng tham quan hợp lý, mức thông tin.
Đợt 2 được chia nhỏ, spec này chỉ lấy **2a** và **2b**:

| Phần | Nội dung | Trong spec này |
| --- | --- | --- |
| **2a** | Kiểm chứng nhịp độ; thời lượng tham quan sát thực tế và cá nhân hóa theo nhịp độ | Có |
| **2b** | Điểm nổi tiếng (xếp hạng và lý do chọn điểm), hiện đánh giá Tripadvisor khi bấm vào điểm | Có |
| 2c | Phong cách riêng cho từng chuyến (đi cùng ai, ưu tiên gì), phải sửa cả Web và Mobile | Để sau |
| Mức thông tin | Chưa ai định nghĩa | Để sau |

Chủ dự án nói ngày 15/12:

- Nhịp độ có rồi nhưng **chưa test kỹ**.
- Thời lượng đang **đặt cứng cho từng điểm**, chưa cá nhân, nhưng người dùng đã tự sửa được số phút.
- Chưa có ý riêng cho "điểm nổi tiếng"; đồng ý hướng dùng Tripadvisor để hiện điểm và đánh giá khi người dùng bấm vào từng điểm. Ngày 15/12 chốt thêm: giữ nguyên giao diện Web và Mobile, giữ `Tripadvisor__Enabled = false` cho tới khi chủ dự án có kết luận chính thức về điều khoản (mục 1.1).
- Đồng ý làm 2a và 2b trước.

### 1.1. Ba quyết định của chủ dự án (15/12/2026)

| # | Quyết định | Hệ quả trong spec |
| --- | --- | --- |
| 1 | Áp hệ số 1,2 (Thong thả) cho cả điểm khách tự thêm ở màn sửa lịch. Ranh giới: điểm bắt buộc lúc tạo (`mandatoryPoiIds`) giữ thời lượng gốc; mọi điểm không bắt buộc (kể cả điểm thêm ở màn sửa) áp hệ số nhịp độ; số phút khách tự gõ (`IsStayCustom`) luôn thắng. | Bảng ranh giới ở mục 6.2; AC-A2.1, AC-A2.2, AC-A2.6. |
| 2 | Chấp nhận lịch Thong thả tạo trước khi bật chính sách sẽ dài thêm 20% ở lần sửa đầu tiên. **Không** thêm cột lưu nhịp độ lúc tạo. | Mục 4 (Không làm), mục 6.2, rủi ro 8. Ghi vào kịch bản UAT. |
| 3 | Giữ nguyên giao diện Web và Mobile như hiện nay; giữ `Tripadvisor__Enabled = false` cho tới khi chủ dự án có kết luận chính thức về điều khoản. Nếu cần tuân thủ thì tách thành **một PR riêng làm trọn gói** BE (tắt cache bằng code), Web và Mobile. | Mục 7.4 điểm 4–5, mục 8, mục 10 (PR-5 chỉ seed mã; PR-6 có điều kiện), AC-B4.2, rủi ro 5. |

## 2. Hiện trạng đã xác minh trong code

| Chủ đề | Hiện trạng | Nơi |
| --- | --- | --- |
| Hàm mục tiêu | `Csp.Mode=WeightedUtility` là chế độ chạy thật (đổi ở `d9048435`, ADR-002). Nhịp độ có tác dụng ở chế độ này. | `appsettings.json` `SchedulingGeneration:Csp`, `docs/adr/ADR-002-*` |
| Nhịp độ | Lấy từ hồ sơ khách (`TravelerProfile.TravelPace`), chưa lưu thì **Moderate**. Bảng tham số mặc định: Relaxed 3 điểm/ngày, Moderate 5, Fast 8 (cộng sức đi và quãng nghỉ). Vượt số điểm là **phạt mềm** (`RhoStops`), không phải ràng buộc cứng. | `PersonalParamsFactory.EffectivePace`, `appsettings.json` `SchedulingGeneration:Personalization:Pace` |
| Bằng chứng nhịp độ đã có | Chỉ tiêu cho chuyến 8 giờ (D2, duyệt 11/11): Relaxed 3 ± 1, Moderate 4–6, Fast 6–8. Test đầu-cuối kiểm thứ tự Relaxed < Fast với Moderate ở giữa. Benchmark corpus c10–c40 × 5 persona trên POI Đà Nẵng với ma trận Mapbox đã ghi. | `specs/UC-10-weighted-personalization-spec.md` (G1, G4), `docs/benchmarks/UC-10-weighted-gate-2026-11-11-g4c.md` |
| Nhịp độ chưa có bằng chứng | Mình chưa thấy kiểm tra riêng cho **từng ngày của chuyến nhiều ngày**, và chưa có lần chạy trên dữ liệu production. **(chưa xác minh)**: có test nào đó đã làm. | |
| Nhịp độ không đổi | Thời lượng tham quan và tập ứng viên. Nhịp độ chỉ đổi số điểm, sức đi, nghỉ. | `ObjectiveCalculator`, `WeightedUtilityKernel` |
| Thời lượng | Một số cố định cho mỗi điểm: `PointOfInterest.AverageVisitDurationMinutes` (`catalog.POIs.avg_visit_duration_minutes`), vào bộ giải qua `GenerationCandidate.VisitDurationMinutes`. `GenerationInput` được dựng ở 3 nơi: `CreateSchedulingRequestCommandHandler.BuildInput` (tạo lịch, và xem trước chỉ với điểm bắt buộc), `ItineraryVersionService` dòng 147 (**tạo lại lịch**, `CreateRegeneratedVersionAsync`) và dòng 797 (`BuildEvaluationContextAsync`, dùng chung cho sửa lịch, gợi ý thêm điểm, lấp chỗ trống và đổi lộ trình Rerouting). Các nơi khác đụng thời lượng: `TripPlanner` dòng 175–179 (chia điểm cho các ngày), `ItineraryVersionService.ToRuleScoredCandidate` dòng 261, và `SuggestSpareTimeFillAsync` dòng 568 (trả thẳng `AverageVisitDurationMinutes` vào `SpareTimeFillCandidate`). `BuildEvaluationContextAsync` hiện chưa đọc `TravelPace`. `SchedulingGenerationSnapshot` chỉ chụp dữ liệu điểm để băm cho idempotency, không dựng ứng viên. Người xây xác nhận danh sách này đủ (kể cả luồng tạo lại). | `CreateSchedulingRequestCommandHandler`, `ItineraryVersionService`, `TripPlanner`, `PreviewSchedulingRequestQueryHandler` |
| Khách sửa phút | Khách gõ số phút từng điểm trên bản nháp (15–600), lưu `ItineraryItems.is_stay_custom`; tạo lại giữ số phút đó. | `ItineraryStop.MinStayMinutes/MaxStayMinutes`, `ItineraryVersionService` |
| Cờ "rút ngắn" | Trang chi tiết lịch báo "rút ngắn" khi số phút của điểm **nhỏ hơn trung bình của điểm** và khách không tự gõ. | `GetItineraryDetailQueryHandler` |
| Xếp hạng điểm | `PersonalizationBaseScorer`: 0,45 danh mục + 0,35 thẻ + 0,10 hành vi + 0,05 cảnh đẹp + 0,05 ảnh. Điểm này chọn nhóm 60 ứng viên (`ProviderPoolSelector`) và là độ hấp dẫn của điểm trong hàm mục tiêu (`WeightedRequestInputsFactory`). Có thể trộn thêm điểm AI (`AiWeight` 0,45); `AiRanking.Enabled=false` trong `appsettings.json`, trạng thái trên Railway **(chưa xác minh)**. | `Scheduling/Personalization/` |
| Lý do chọn điểm | `PersonalizedVisitReasons.Describe` ghép: Điểm bạn đã chọn / Hợp sở thích / Đi vào khung giờ đẹp / Gần lộ trình / Vừa thời gian chuyến đi. "Hợp sở thích" dựa trên `PreferenceScore` (số nguyên riêng, không phải điểm ở dòng trên). Bước giờ-đẹp (`WithTimeOfDay`) chỉ giữ lại 3 loại phần cũ. | `Scheduling/Common/PersonalizedVisitReasons.cs` |
| Thẻ "Nổi bật" | Có trong từ điển thẻ (`database/queries/20261205_unify_poi_interest_tags.sql`) và bị loại khỏi các ô chọn sở thích (`TravelerPreferenceCatalog`). `GenerationCandidate.Tags` mang tên thẻ vào bộ giải. Ai gắn và theo tiêu chí nào: **chưa rõ**. | |
| Tripadvisor | Đã tích hợp (Review 2): client Terra, `GET /api/v1/pois/{id}/external-reviews` (công khai) và `GET .../translation` (Traveler, dịch bằng Gemini qua `GeminiReviewTranslator`), khối hiển thị trên Web và Mobile. **Cả hai client chỉ hiện chữ** "Tripadvisor · 4,2/5 · 717 đánh giá": không logo, không hình bong bóng (`ratingImageUrl` có trong API nhưng không hiển thị), không link ra ngoài (`TripadvisorAttribution.tsx`, `external_reviews_sheet.dart`). Chỉ lưu `tripadvisor_location_id`. `Tripadvisor__Enabled` mặc định tắt; điểm và đánh giá được cache `CacheMinutes` = 720 phút, trong khi code ép tối thiểu 1 phút (`TerraTripadvisorClient.cs:170`); bản dịch cũng được cache (`GeminiReviewTranslator.cs:96`); ngân sách 40 đơn vị/ngày, lần xem đầu mỗi điểm tốn 2 đơn vị, hết ngân sách thì ẩn khối. Cache, logo/link và dịch bằng AI đã là ba **quyết định mở của chủ dự án** trong bảng tuân thủ của `POI-detail-enrichment-spec.md`. | `specs/POI-detail-enrichment-spec.md`, `plans/REVIEW2-04-09-plan.md` |

## 3. Số liệu Azure (15/12/2026)

| Chỉ số | Giá trị |
| --- | --- |
| Tổng số điểm | 3.141 (Active 2.889, Inactive 252) |
| Active và có giờ mở cửa (planner chọn được) | 2.886 |
| Trong đó thời lượng đúng 60 phút | 2.057 (71%); có 13 giá trị khác nhau |
| 60 phút theo loại (trên tổng Active + có giờ) | Ẩm thực 1.501/1.732; Lưu trú 153/168; Danh lam & Di sản 136/151; Giáo dục 64/69; Kiến trúc 51/61; Văn hóa 57/222; Mua sắm 30/92; Thiên nhiên 2/136 |
| Ngoài Ẩm thực và Lưu trú, còn ở 60 phút | khoảng 403 điểm |
| Thẻ "Nổi bật" | 211 điểm (6,7% của 3.141). Trong đó 199 điểm planner chọn được (6,9% của 2.886); 107 trong 199 điểm đó đang ở 60 phút |
| Mã Tripadvisor | **0** điểm có giá trị |
| Đánh giá điểm trong app | 124 lượt trên 43 điểm; yêu thích 15 lượt trên 14 điểm; sự kiện hành vi 492 |

Kết luận từ số liệu: dữ liệu người dùng quá thưa để tính độ nổi tiếng; thời lượng sai chủ yếu là **vấn đề dữ liệu** ở các loại điểm ngoài ẩm thực; seed ngày 13/12 gắn mã Tripadvisor cho 35/41 điểm tuyển chọn **chưa thấy hiệu lực** trên Azure.

## 4. Mục tiêu, không làm, coi là thất bại

**Mục tiêu**

- Có bằng chứng đo được rằng ba nhịp độ cho số điểm đúng chỉ tiêu D2, cho cả lịch 1 ngày và từng ngày của chuyến nhiều ngày.
- Thời lượng tham quan sát thực tế hơn: sửa dữ liệu các điểm đang mang số mặc định 60 và cho nhịp độ Thong thả ở lâu hơn một chút.
- Điểm "Nổi bật" được ưu tiên nhẹ khi xếp hạng và có lý do hiển thị cho khách.
- Bấm vào điểm nổi bật thấy điểm và đánh giá Tripadvisor, đúng điều khoản của họ.

**Không làm**

- Phong cách riêng cho từng chuyến (2c), mức thông tin.
- Dùng điểm hay nội dung Tripadvisor để xếp hạng, hoặc lưu nó vào database.
- Tự học thời lượng từ số phút khách sửa (chỉ làm báo cáo, mục 6.4).
- Đổi bộ giải CSP, đổi chế độ hàm mục tiêu, bật xếp hạng AI.
- Thêm cột hay bảng mới, kể cả cột lưu nhịp độ lúc tạo lịch (quyết định 2). Không có migration trong spec này.
- Sửa giao diện Web hoặc Mobile, hoặc bật `Tripadvisor__Enabled` (quyết định 3).

**Coi là thất bại nếu**

- Hệ thống tự đổi thời lượng của điểm khách đã chọn mà khách không biết.
- Lịch Thong thả hoặc Vừa phải mất chỉ tiêu D2 sau khi đổi thời lượng.
- Lịch 1 ngày hoặc chuyến nhiều ngày đang chạy bị hỏng; cờ "rút ngắn" báo sai.
- Lý do "Hợp sở thích" hiện cho điểm chỉ nổi bật mà khách không thích loại đó.
- Dùng Tripadvisor trái điều khoản (lưu nội dung, thiếu logo).
- Seed ghi đè thời lượng mà staff đã sửa.

## 5. Các cách đã cân nhắc

### 5.1. Thời lượng

| Cách | Được | Mất |
| --- | --- | --- |
| A. Chỉ nhân theo nhịp độ | Nhanh, không đụng dữ liệu | Nhân lên số 60 sai vẫn sai |
| B. Chỉ sửa dữ liệu | Hết số mặc định vô nghĩa | Vẫn một số cố định cho mọi người |
| **C. Sửa dữ liệu và nhân theo nhịp độ (chọn)** | Sửa gốc rồi mới cá nhân hóa; mỗi bước độc lập | Hai việc |
| D. Bảng thời lượng riêng theo nhóm khách | Cá nhân hóa mạnh | Cần schema mới và dữ liệu chưa có |

### 5.2. Điểm nổi tiếng

| Cách | Được | Mất |
| --- | --- | --- |
| **A. Dùng thẻ "Nổi bật" có sẵn, rà lại danh sách (chọn)** | Không đổi schema, staff sửa được qua UC-52 | Chất lượng phụ thuộc người rà |
| B. Cột mới `popularity_tier` | Chia nhiều bậc | Cần migration; chưa có dữ liệu để chia bậc |
| C. Tính từ đánh giá và yêu thích trong app | Khách quan | Quá thưa (mục 3) |
| D. Dùng điểm Tripadvisor để xếp hạng | Khách quan | Điều khoản cấm lưu và cache nên mỗi lần xếp lại phải gọi lại; hạn mức nhỏ; Terra không cấp phép dùng nội dung cho AI/ML nếu không có thỏa thuận riêng |

### 5.3. Nhịp độ

| Cách | Nhận xét |
| --- | --- |
| Đổi `PaceParams` ngay | Chưa có bằng chứng lệch, không đổi |
| **Đo trước, đổi cấu hình chỉ khi lệch (chọn)** | Rẻ; nếu lệch thì chỉ sửa `appsettings.json` và `Personalization.Version` |

## 6. Thiết kế 2a

### 6.1. A1: bằng chứng nhịp độ

- **Chuẩn đo.** Chỉ tiêu D2 chỉ có cho chuyến **8 giờ** (ADR-002 mục 2). Vì vậy đo ở 8 giờ mỗi ngày để so thẳng với D2. Chuyến nhiều ngày mặc định 12 giờ mỗi ngày (08:00–20:00, chốt ở bước 1b) thì chạy thêm và **chỉ báo cáo**, không đánh đạt hay lệch vì chưa có chỉ tiêu. Nếu số điểm ở 12 giờ trông bất thường thì đưa thành câu hỏi cho chủ dự án.
- Cùng một yêu cầu Đà Nẵng, chạy ba nhịp độ trên corpus có ma trận Mapbox đã ghi.
  - Lịch 1 ngày: dùng `tools/benchmarks/weighted-gate`.
  - Chuyến nhiều ngày: cần **harness mới chạy `TripPlanner`**, vì công cụ hiện chỉ chạy lịch 1 ngày (`TripPlanner` mới có ở mức test, `TripPlannerTests`).
- Báo cáo `docs/benchmarks/UC-10-pace-check-<ngày>.md`: số điểm mỗi ngày, thời gian di chuyển, nghỉ, phút vượt giờ; không có ngày trống khi còn ứng viên phù hợp.
- Một test ghim: chưa lưu nhịp độ thì dùng Moderate.
- Nếu lệch D2 ở 8 giờ: chỉ đổi `PaceParams` trong cấu hình, tăng `Personalization.Version`, và là quyết định riêng gửi chủ dự án. Không sửa bộ giải.
- Kiểm chứng trên production là UAT riêng, tạo lịch thật, cần hỏi chủ dự án trước.
- Người xây kiểm tra thủ công rằng nhịp độ chọn được và lưu được trên Web và Mobile (không cần code).

### 6.2. A2: chính sách thời lượng

- Thêm `VisitDurationPolicy` (file mới trong `Scheduling/Personalization/`).
- Hệ số theo nhịp độ **(đề xuất)**: Relaxed 1,2; Moderate 1,0; Fast 1,0. Cấu hình `SchedulingGeneration:Personalization:VisitDurationFactor`, hợp lệ trong 0,5–1,5.
  - Fast giữ 1,0 vì chỉ tiêu D2 của Fast đã calibrate với thời lượng gốc, và cờ "rút ngắn" sẽ báo sai nếu thời lượng mặc định ngắn hơn trung bình của điểm.
- Công thức: `hiệu lực = clamp(làm tròn 5 phút (gốc × hệ số, MidpointRounding.AwayFromZero), 15, 600)`.
- **Áp dụng tập trung trên danh sách ứng viên**: một hàm `Apply(candidates, mandatoryPoiIds, pace)` gọi ngay trước `WithStays` (để số phút khách gõ vẫn thắng) và trước `WeightedRequestInputsFactory`, ở mọi nơi dựng `GenerationInput` nêu ở mục 2: `BuildInput`, `ItineraryVersionService` dòng 147 (tạo lại lịch) và dòng 797 (sửa lịch và các luồng dùng chung). Không rải ở từng chỗ gọi `ToCandidate` vì có 5 nơi gọi (tạo, xem trước, `TripPlanner` hai chỗ, `ToRuleScoredCandidate`).
  - `BuildEvaluationContextAsync` phải đọc `TravelPace` của khách. Hàm này cũng phục vụ Rerouting nên Rerouting cũng nhận hệ số.
  - Điểm lấp chỗ trống (`SuggestSpareTimeFillAsync`) lấy `StayDurationMinutes` từ mục mô phỏng (`simulatedItem`) thay vì trả `AverageVisitDurationMinutes`, để số hiển thị khớp số đã mô phỏng.
  - `TripPlanner` (dòng 175–179) dùng thời lượng để chia điểm cho các ngày: người xây quyết định có áp hệ số ở đó để khớp với lịch từng ngày không, và ghi lại quyết định.
  - Xem trước (`PreviewSchedulingRequestQueryHandler` dòng 106) chỉ có điểm bắt buộc nên không đổi.
- **Ranh giới áp hệ số (chủ dự án chốt, quyết định 1).** Thứ tự ưu tiên từ trên xuống:

  | Loại điểm | Thời lượng hiệu lực |
  | --- | --- |
  | Số phút khách tự gõ (`IsStayCustom`), ở mọi thời điểm | **Số khách gõ**, luôn thắng |
  | Điểm bắt buộc lúc tạo (`MandatoryPoiIds`) | **Thời lượng gốc** của điểm |
  | Mọi điểm không bắt buộc còn lại: hệ thống chọn, điểm lấp chỗ trống, và điểm khách tự thêm ở màn sửa lịch | Gốc × hệ số nhịp độ (làm tròn theo công thức trên) |

  Lý do: thời lượng của một điểm không được đổi chỉ vì khách sửa điểm khác. Cái giá: điểm khách thêm ở màn sửa cũng dài 1,2 lần (Thong thả); khách sửa được số phút và số khách gõ luôn thắng.
- **Hệ quả đã được chủ dự án chấp nhận (quyết định 2).** Nhịp độ lấy từ hồ sơ **tại thời điểm tạo hoặc sửa**, không lưu cùng lịch và **không thêm cột** để lưu:
  - Lịch Thong thả tạo trước khi bật chính sách: lần sửa đầu sau khi bật làm các điểm không bắt buộc và không do khách gõ dài thêm 20%.
  - Khách đổi nhịp độ rồi sửa lịch cũ: các điểm không bắt buộc đổi theo nhịp độ mới ở lần sửa đó.
  - Cả hai ghi vào kịch bản UAT, không coi là lỗi.
- **Tương tác với nén thời lượng và cờ "rút ngắn":**
  - `ShorterVisitFitter` chỉ nén điểm bắt buộc nên không bị ảnh hưởng.
  - `EvaluateStopsAsync` (`ItineraryVersionService`, quanh dòng 851–886) chạy `ElasticVisitCompression` lên **mọi điểm không do khách gõ**, gồm cả điểm không bắt buộc đã nhân 1,2. Biên nén tính từ thời lượng hiệu lực (ví dụ 70 phút → tối thiểu 53, không phải 60 → 45). Chấp nhận: Relaxed nén được ít hơn; đây là giới hạn thiết kế.
  - Cờ "rút ngắn" giữ định nghĩa "ngắn hơn thời lượng gốc của điểm trong catalog". Điểm Relaxed 70 phút bị nén xuống 65 hoặc 60 phút **không** được báo là rút ngắn; đây là giới hạn thiết kế đã biết.
  - Test cho cả hai (AC-A2.4).

### 6.3. A3: sửa dữ liệu thời lượng

- Phạm vi ưu tiên: điểm Active, có giờ mở, thời lượng **đúng 60**, không phải Lưu trú, không phải Ẩm thực: khoảng 403 điểm. Lấy trước 107 điểm "Nổi bật".
- Ẩm thực (1.501 điểm) làm ở bước sau và chỉ tách theo thẻ (đồ uống, ăn vặt, quán ăn), vì ẩm thực không nằm trong tự xếp lịch (D3).
- Quy trình:
  1. Truy vấn SELECT xuất bảng rà soát (CSV): điểm, loại, thẻ, số phút hiện tại, số phút đề xuất theo quy tắc loại. Số phút đề xuất chỉ để điền sẵn, người rà chốt từng dòng.
  2. Nhóm rà từng dòng.
  3. Seed `database/seeds/<ngày>_refine_poi_visit_durations.sql`: fill-only, `@DryRun = 1` mặc định, chỉ cập nhật dòng **còn đúng 60** và nằm trong danh sách đã duyệt (nhúng id), ghi giá trị cũ ra bảng hoặc tệp để hoàn tác. Chạy lần hai không đổi gì.
  4. Chạy trên Azure sau khi hỏi chủ dự án.
- Không đụng điểm khác 60 (staff đã có thể sửa) và không đụng Lưu trú.

### 6.4. A4: báo cáo số phút khách sửa

- Truy vấn chỉ đọc `database/queries/<ngày>_custom_stay_report.sql`: theo từng điểm, số lần khách sửa, trung vị, so với trung bình của điểm.
- Dùng để quyết định sau này có lấy số phút khách sửa làm mặc định không. Không tự học trong spec này. Dữ liệu chỉ có từ 12/12 nên còn ít.

## 7. Thiết kế 2b

### 7.1. B1: điểm nổi bật trong xếp hạng

- `PersonalizationPoiFeatures.Notable` (1 khi điểm có thẻ "Nổi bật", chuẩn hóa bằng `NormalizePoiPreferenceToken`, token `noi bat`, từ tên thẻ đã có trong `GenerationCandidate.Tags` hoặc nơi dựng đặc trưng).
- `PersonalizationRankingOptions.NotableWeight`, hợp lệ trong 0–0,2.
- **Giữ điểm cơ sở trong [0, 1].** `PersonalizationRankingOptionsValidator` khóa tổng 5 trọng số gốc bằng 1; `PoiRankingOrchestrator.BlendScore` không clamp; `WeightedRequestInputsFactory` chặn điểm ngoài [0, 1] bằng `Invariant.Check` nên một điểm vượt 1 làm hỏng lần xếp lịch. Vì vậy **không cộng thẳng** `NotableWeight × Notable`. Công thức chọn:
  - `điểm = (1 − NotableWeight) × điểm_gốc + NotableWeight × Notable`.
  - Điểm nổi bật hơn điểm không nổi bật đúng `NotableWeight` khi điểm gốc bằng nhau; thứ tự bên trong mỗi nhóm giữ nguyên; không bao giờ vượt 1; không cần clamp; validator giữ nguyên.
  - `NotableWeight` = 0 cho kết quả giống hệt hiện nay.
  - Cái giá: phần điểm gốc co lại (1 − `NotableWeight`) so với điểm AI khi trộn (5% ở mức 0,05). Phương án clamp bị loại vì làm điểm cao nhất "bão hòa" và xóa mất bonus của đúng những điểm tốt nhất.
- Giá trị: mặc định trong code **0** (các test dựng option vẫn đúng); `appsettings.json` đặt **0,05** sau khi đo ở AC-B1.3.
- Ảnh hưởng: chọn nhóm 60 ứng viên và độ hấp dẫn trong hàm mục tiêu.
- `PersonalizationFeatureBuilder.Build` còn được gọi bởi endpoint gợi ý điểm (`GetPoiRecommendationsQueryHandler`, `Features/Personalization/Recommendations`), nên thứ tự gợi ý ở đó cũng đổi khi `NotableWeight` > 0. **(đề xuất)** áp dụng cho cả hai vì dùng chung một thang điểm; người xây xác nhận các test hiện có ở đó không vỡ.
- Không đổi `PreferenceScore`, nên lý do "Hợp sở thích" không bị ảnh hưởng.

### 7.2. B2: lý do chọn điểm

- Thêm phần "Điểm nổi bật" vào `PersonalizedVisitReasons.Describe` cho điểm **không bắt buộc** có thẻ "Nổi bật", qua tham số mới **ở cuối với giá trị mặc định** `bool isNotable = false` để các test đang gọi `Describe` bằng tham số tên (`PersonalizedVisitReasonsTests`) vẫn biên dịch. Thứ tự: Điểm bạn đã chọn | Hợp sở thích | **Điểm nổi bật** | Khung giờ đẹp | Gần lộ trình.
- `WithTimeOfDay` hiện chỉ giữ ba loại phần cũ; phải thêm phần mới vào danh sách giữ, nếu không nó bị mất sau bước giờ-đẹp.
- Chế độ `Lexicographic` giữ mã tiếng Anh như cũ. Không đổi schema, không đổi client.
- `ItineraryExplanationFallback` chọn mẫu câu theo thứ tự: điểm bắt buộc; khớp sở thích (có "preference", "sở thích" hoặc "interest" trong lý do); điểm có tên danh mục (`SuggestedWithCategory`); lý do lân cận ("near", "gần", "thuận tiện"); còn lại là mẫu chung. Lý do chỉ có "Điểm nổi bật" không chứa từ khóa nào, nên điểm có danh mục rơi vào `SuggestedWithCategory`, điểm không có danh mục rơi vào mẫu chung. Chữ "nổi bật" trong file này chỉ là lời văn của mẫu điểm bắt buộc. Thêm test xác nhận câu giải thích hợp lý với lý do mới (AC-B2.3).

### 7.3. B3: rà danh sách "Nổi bật"

- Xuất 211 điểm có thẻ (199 điểm planner chọn được) để nhóm rà. Staff hoặc admin sửa thẻ qua màn Cập nhật POI (UC-52), không cần code.
- Tiêu chí **(đề xuất)**: địa danh hoặc điểm đến người ngoài thường nhắc tới; không phải quán nhỏ. Giữ dưới 10% số điểm planner chọn được (hiện 6,9%), vì gắn quá nhiều thì mức cộng mất tác dụng phân biệt.
- Ai gắn thẻ và khi nào: người xây tra thử (audit log) rồi ghi vào báo cáo. **(chưa xác minh)**

### 7.4. B4: Tripadvisor khi bấm vào điểm (vận hành và tuân thủ)

Phần hiển thị đã có. Việc còn lại là dữ liệu, cấu hình và điều khoản:

1. **Gắn mã** cho nhóm "Nổi bật" bằng seed fill-only theo mẫu `20261213_seed_poi_tripadvisor_links.sql`: id lấy từ URL công khai, đối chiếu tên và địa chỉ, `@DryRun = 1` mặc định, kiểm lại bằng Terra location details khi có key.
2. **Đối chiếu seed 13/12**: Azure đang 0 điểm có mã. Xác định seed chưa chạy, hay bộ 41 điểm tuyển chọn khác bộ 3.141 điểm.
3. **Hạn mức và tính tiền**: chủ dự án xem cổng Tripadvisor (đang dùng bản Terra hay Content API cũ, số lượt miễn phí, vượt có tự tính tiền không) rồi ghi lại. `DailyCallBudget` đặt theo hạn mức thật; mặc định 40/ngày tương đương khoảng 1.200 đơn vị mỗi tháng. Các nguồn bên thứ ba nói khác nhau về mức miễn phí (500, 1.000 hay 5.000), **chưa có trang chính thức xác nhận**.
4. **`Tripadvisor__Enabled` giữ `false`** trên Railway cho tới khi chủ dự án có kết luận chính thức về điều khoản (quyết định 3). Bật lên sau đó vẫn hỏi chủ dự án trước.
5. **Tuân thủ điều khoản.** Chủ dự án chốt: **giữ nguyên giao diện Web và Mobile như hiện nay**. Nếu kết luận cho thấy cần tuân thủ thì tách thành **một PR riêng làm trọn gói** (BE tắt cache bằng code, Web, Mobile; xem PR-6 ở mục 10), không làm lẻ từng phần. Ba điểm sau đã là quyết định mở của chủ dự án trong `specs/POI-detail-enrichment-spec.md`. Spec này **không tự quyết**, chỉ đặt chúng làm điều kiện trước khi bật cho người dùng thật:
   - **Cache.** Chính sách hiện hành chỉ cho cache mã địa điểm. Hệ thống cache điểm và đánh giá 12 giờ, và cache cả bản dịch. Có bị coi là vi phạm không: **chưa xác minh**. Lưu ý kỹ thuật: đặt `CacheMinutes = 0` **không tắt được cache**, vì `TerraTripadvisorClient` ép tối thiểu 1 phút (`Math.Clamp(..., 1, ...)`). Muốn tắt phải sửa code để bỏ qua `IMemoryCache` khi `CacheMinutes <= 0`, và tắt cache thì số lượt gọi (tính tiền, tính vào ngân sách) tăng nhiều lần.
   - **Logo, bong bóng, link.** Điều khoản yêu cầu logo Tripadvisor gần nội dung (cao ít nhất 20px), bong bóng điểm lấy từ API và link về Tripadvisor. **Cả Web lẫn Mobile** hiện chỉ hiện chữ, không logo, không bong bóng, không link. Giữ nguyên cho tới khi có kết luận; nếu phải tuân thủ thì làm trong PR trọn gói riêng nói ở trên.
   - **Dịch bằng Gemini.** Bản dịch đánh giá do AI (`GET .../translation`) có thể cần thỏa thuận riêng (điều khoản Terra không cấp phép dùng nội dung cho AI/ML nếu không có thỏa thuận). **Chưa xác minh.**
6. Không dùng điểm Tripadvisor để xếp hạng hay lưu.

## 8. Web và Mobile

- 2a và 2b không đổi API nên **không cần sửa client**: số phút từng điểm và chuỗi lý do được hiển thị nguyên văn.
- Trang chi tiết điểm trên Web hiển thị toàn bộ `detail.tags`, gồm cả "Nổi bật" (`PoiDetailPage.tsx`). Với Mobile, người xây kiểm tra thẻ có hiện không. **(chưa xác minh)**
- **Giữ nguyên giao diện Web và Mobile** (quyết định 3), kể cả khối Tripadvisor hiện chỉ có chữ. Khối này không hiện cho người dùng thật vì `Tripadvisor__Enabled = false`.
- Nếu chủ dự án kết luận cần tuân thủ điều khoản (logo, bong bóng, link, tắt cache, dịch AI): làm trong **một PR riêng trọn gói** BE + Web + Mobile (PR-6, mục 10), nằm ngoài phạm vi spec này cho tới lúc đó.

## 9. Tiêu chí nghiệm thu

### 9.1. Tiêu chí kiểm bằng test tự động

- **AC-A1.2**: test ghim Moderate khi chưa lưu nhịp độ.
- **AC-A2.1**: với Relaxed, điểm không bắt buộc và không do khách gõ phút có thời lượng `làm tròn 5 phút (gốc × 1,2, AwayFromZero)` trong 15–600; Moderate và Fast bằng gốc; điểm bắt buộc luôn bằng gốc.
- **AC-A2.2**: số phút khách gõ thắng chính sách ở tạo lại, sửa và đổi điểm.
- **AC-A2.3**: có test cho từng luồng: tạo lịch; tạo lại lịch (`ItineraryVersionService` dòng 147, `CreateRegeneratedVersionAsync`); `BuildEvaluationContextAsync` (dòng 797: sửa lịch, gợi ý thêm điểm, lấp chỗ trống, Rerouting); chia ngày của `TripPlanner`. Điểm lấp chỗ trống lấy thời lượng từ mục mô phỏng, không từ `AverageVisitDurationMinutes`. Không luồng nào bỏ qua chính sách.
- **AC-A2.4**: Relaxed bị nén một phần ở `EvaluateStopsAsync` vẫn cho kết quả hợp lệ. Cờ "rút ngắn" giữ định nghĩa "ngắn hơn thời lượng gốc": điểm Relaxed 70 phút nén xuống 65 hoặc 60 không bị báo; nén xuống dưới 60 thì báo; điểm khách tự gõ không bao giờ bị báo.
- **AC-A2.6**: ranh giới (quyết định 1): (a) điểm bắt buộc giữ thời lượng gốc ở mọi luồng; (b) điểm khách tự thêm ở màn sửa lịch, không bắt buộc và không gõ phút, được nhân hệ số Relaxed; (c) số phút khách gõ thắng cả hệ số lẫn điểm bắt buộc; (d) không có cột mới nào trong database để lưu nhịp độ lúc tạo (quyết định 2): hành vi "lịch Relaxed cũ dài thêm 20% ở lần sửa đầu" được ghim bằng một test.
- **AC-B1.1**: `NotableWeight` = 0 thì kết quả xếp hạng giống hệt hiện nay (test đối chiếu).
- **AC-B1.2**: với trọng số > 0, điểm nổi bật xếp trước điểm giống hệt không nổi bật đúng một lượng `NotableWeight`; trọng số ngoài 0–0,2 bị từ chối khi khởi động.
- **AC-B1.4**: endpoint gợi ý điểm với `NotableWeight` = 0 cho thứ tự giống hệt hiện nay; với trọng số > 0, điểm nổi bật xếp trước điểm giống hệt không nổi bật.
- **AC-B1.5**: điểm cơ sở luôn trong [0, 1]: điểm có điểm gốc cao nhất, `Notable` = 1, `NotableWeight` = 0,2 và điểm AI bằng 1 cho điểm cuối ≤ 1; `Invariant.Check` ở `WeightedRequestInputsFactory` không bị kích hoạt; phép trộn `BlendScore` cũng không vượt 1.
- **AC-B2.1**: điểm nổi bật không bắt buộc, không khớp sở thích, có lý do "Điểm nổi bật" (không có "Hợp sở thích"); điểm bắt buộc không có phần này.
- **AC-B2.2**: lý do "Điểm nổi bật" còn nguyên sau `WithTimeOfDay`; các test `PersonalizedVisitReasonsTests` hiện có vẫn qua.
- **AC-B2.3**: test `ItineraryExplanationFallback` với lý do chỉ có "Điểm nổi bật": điểm có danh mục ra câu `SuggestedWithCategory`, điểm không có danh mục ra câu chung; không câu nào nói sai (ví dụ nhắc "sở thích" khi không khớp).

### 9.2. Điều kiện vận hành và release gate

Các điều kiện này kiểm bằng báo cáo, truy vấn hoặc xác nhận của chủ dự án, không nằm trong CI.

- **AC-A1.1**: báo cáo `pace-check` có số liệu 3 nhịp độ × lịch 1 ngày và 3 nhịp độ × chuyến 3 ngày, ở 8 giờ mỗi ngày (kèm 12 giờ chỉ để báo cáo), kèm kết luận đạt hoặc lệch.
- **AC-A1.3**: kết luận "đạt" khi số điểm mỗi ngày ở 8 giờ nằm trong khoảng D2 của nhịp độ đó (Relaxed 3 ± 1, Moderate 4–6, Fast 6–8) và không có ngày trống khi còn ứng viên phù hợp.
- **AC-A2.5**: kết quả `weighted-gate` sau PR-2: lịch Relaxed 8 giờ vẫn trong 2–4 điểm; Moderate và Fast không đổi.
- **AC-A3.1**: bảng rà soát xuất ra đủ số điểm đúng 60 phút ngoài Lưu trú và Ẩm thực, kèm đề xuất.
- **AC-A3.2**: seed chạy 2 lần không đổi gì ở lần hai; dry-run không ghi; giá trị cũ lưu để hoàn tác; không đụng điểm khác 60.
- **AC-B1.3**: đo trên persona corpus trước và sau, với **bản sao fixture trong lớp mới** (ví dụ `NotableCorpus`) gắn thẻ "Nổi bật" cho một tập ứng viên cố định, chọn theo id, chiếm khoảng 7% ứng viên và được ghi trong báo cáo. Các fixture hiện có (`*ScenarioFactory*`) hiện không có điểm nào mang thẻ này và **không được đổi**, để benchmark và test cũ không lệch. Kết quả đạt khi: tỷ lệ điểm nổi bật trong lịch tăng; số điểm khớp sở thích của từng persona không giảm; chỉ tiêu D2 vẫn đạt.
- **AC-B3.1**: danh sách "Nổi bật" sau khi rà dưới 10% số điểm planner chọn được.
- **AC-B4.1**: mỗi điểm được gắn mã có tên và địa chỉ khớp bản ghi Tripadvisor (ghi nguồn đối chiếu); seed idempotent, dry-run mặc định.
- **AC-B4.2**: có kết luận bằng văn bản của chủ dự án về hạn mức, tính tiền, cache, logo/link và dịch bằng AI trước khi bật cờ cho người dùng thật. Cho tới lúc đó `Tripadvisor__Enabled` vẫn `false` và Web, Mobile không đổi. Nếu kết luận đòi tuân thủ thì có PR riêng trọn gói (PR-6) và kết luận đó là điều kiện bật cờ.

## 10. Công việc theo PR

Làm tuần tự để mỗi thay đổi hành vi được đo riêng trên cùng corpus.

| PR | Nội dung | Ghi chú |
| --- | --- | --- |
| 1 | A1: harness `TripPlanner`, báo cáo và test nhịp độ | Không đổi hành vi trừ khi báo cáo cho thấy lệch |
| 2 | A2: `VisitDurationPolicy`, cấu hình, nối vào các luồng | Không đổi thư mục bị băm nếu hàm nằm ở `Scheduling/Personalization/` (mục 11); chạy `weighted-gate` cho AC-A2.5 |
| 3 | A3, A4, B3: script xuất, seed, truy vấn báo cáo | Không có code ứng dụng; làm song song được; áp lên Azure phải hỏi trước |
| 4 | B1, B2: điểm nổi bật và lý do | Sau PR-2; đổi `Scheduling/Common/PersonalizedVisitReasons.cs` nên phải chạy lại báo cáo `solver-comparison`; đặt `NotableWeight` 0,05 ở PR cấu hình riêng nếu AC-B1.3 đạt |
| 5 | B4: chỉ seed mã Tripadvisor (fill-only, dry-run mặc định) | Không bật cờ, không đổi Web và Mobile; áp seed lên Azure hỏi trước |
| 6 (có điều kiện) | Tuân thủ Tripadvisor trọn gói: BE tắt cache bằng code (bỏ qua `IMemoryCache` khi `CacheMinutes <= 0`), Web và Mobile hiện logo, bong bóng, link | Chỉ làm khi chủ dự án kết luận cần tuân thủ; một PR duy nhất cho cả ba phần; bật `Tripadvisor__Enabled` hỏi trước |

## 11. Ràng buộc kiểm chứng và triển khai

- `SolverComparisonReport.SourceInputs` băm đúng `Scheduling/Common`, `Scheduling/Csp`, `Scheduling/Routing` và 4 tệp fixture/runner (`OptionalRouteOptimizationScenarios.cs`, `SolverComparisonCorpus.cs`, `ProductRulePlanComparison.cs`, `tools/benchmarks/solver-comparison/Program.cs`). **Không băm `Scheduling/Personalization/`.** Công cụ `weighted-gate` không băm mã nguồn.
- Hệ quả: chỉ PR đụng các thư mục bị băm mới phải chạy lại `tools/benchmarks/solver-comparison` và commit báo cáo mới. Theo thiết kế ở trên đó là PR-4 (`PersonalizedVisitReasons.cs` nằm ở `Scheduling/Common`). PR-2 không đổi hash nếu `VisitDurationPolicy` nằm ở `Scheduling/Personalization/` và các chỗ gọi nằm ở `Create/` và `Itineraries/Common/`; nếu người xây đặt hàm vào `Scheduling/Common` thì PR-2 cũng phải chạy lại báo cáo.
- Database-first: không migration, không EF migration. Seed và truy vấn không nằm trong CI.
- Seed chỉ áp lên Azure khi chủ dự án đồng ý, chạy dry-run trước.
- Test Golden chạy ở `-c Release` (Debug làm vài test lỗi giả).
- Bật cờ nào trên Railway cũng hỏi trước và tắt lại nếu chỉ để thử.

## 12. Rủi ro và việc còn mở

| # | Điều | Cách xử lý |
| --- | --- | --- |
| 1 | Hệ số Relaxed 1,2 và Fast 1,0 là đề xuất | Chỉnh trong cấu hình. Muốn Fast ngắn hơn thì phải sửa cờ "rút ngắn", nhưng hệ thống không lưu nhịp độ lúc tạo lịch |
| 2 | Trang chi tiết điểm hiện thời lượng gốc, lịch Relaxed dài hơn 20% | Chấp nhận; ghi chú nếu khách hỏi |
| 3 | Thẻ "Nổi bật" chưa rõ nguồn gốc | B3 rà lại trước khi bật `NotableWeight` |
| 4 | Điểm AI trộn 45% nếu bật; phần "Nổi bật" chỉ nằm ở 55% điểm cơ sở | Đo khi AI bật; hiện mặc định tắt |
| 5 | Tripadvisor: hạn mức, tính tiền, cache, logo/link (cả Web và Mobile), dịch bằng Gemini chưa được xác nhận | Đã chốt: cờ giữ `false`, giao diện giữ nguyên cho tới khi có kết luận chính thức; nếu cần tuân thủ thì một PR riêng trọn gói (PR-6). B4 điểm 3 và 5 là điều kiện trước khi bật cho người dùng thật |
| 6 | Nhịp độ chưa có kiểm tra riêng cho chuyến nhiều ngày; D2 chỉ có cho 8 giờ | A1 đo 8 giờ để so D2, 12 giờ chỉ báo cáo |
| 7 | 2c và "mức thông tin" chưa có định nghĩa | Làm sau, spec riêng |
| 8 | Lịch Relaxed cũ dài thêm 20% ở lần sửa đầu sau khi bật; đổi nhịp độ rồi sửa lịch cũ cũng đổi thời lượng | **Đã chốt chấp nhận** (quyết định 2), không thêm cột lưu nhịp độ; ghi vào kịch bản UAT |
| 9 | Relaxed nén được ít hơn một chút, và cờ "rút ngắn" không báo khi nén từ 70 xuống 60–65 | Giới hạn thiết kế đã biết (mục 6.2), có test |

## 13. Các quyết định mình tự đưa ra

Ba quyết định của chủ dự án nằm ở mục 1.1 (không liệt kê lại ở đây). Các mục dưới do mình đề xuất, cần người duyệt xem lại:

1. Chia đợt 2 thành 2a, 2b, 2c; chỉ làm 2a, 2b.
2. Đo nhịp độ trước, chỉ đổi cấu hình khi lệch; đo ở 8 giờ mỗi ngày để so D2, 12 giờ chỉ báo cáo.
3. Giá trị hệ số thời lượng: Relaxed 1,2, Moderate 1,0, Fast 1,0 (ranh giới áp dụng đã được chốt ở mục 1.1, quyết định 1).
4. Áp tập trung trên danh sách ứng viên, ngay trước `WithStays`, ở mọi nơi dựng `GenerationInput`.
5. Làm tròn 5 phút, `AwayFromZero`; giữ giới hạn 15–600 sẵn có.
6. Chấp nhận hai giới hạn thiết kế: biên nén tính từ thời lượng hiệu lực, và cờ "rút ngắn" so với thời lượng gốc.
7. Sửa dữ liệu ngoài Ẩm thực trước; seed fill-only chỉ trên dòng còn đúng 60.
8. Dùng thẻ "Nổi bật" có sẵn, không thêm cột; công thức `(1 − w) × điểm_gốc + w × Notable` thay vì cộng thẳng hay clamp; trọng số 0,05, mặc định 0 trong code; áp cả cho endpoint gợi ý điểm.
9. Giữ danh sách "Nổi bật" dưới 10%.
10. Không dùng điểm Tripadvisor để xếp hạng hay lưu; ba điều khoản (cache, logo/link, dịch AI) là điều kiện bật, không do spec này quyết. Cờ giữ `false` và giao diện giữ nguyên cho tới khi có kết luận (quyết định 3).
11. Thứ tự PR và việc tuần tự hóa PR-2, PR-4 để đo từng thay đổi riêng.

## 14. Lệnh kiểm chứng

```bash
dotnet test TripMate.slnx -c Release --no-restore --filter "Category!=SqlServer&Category!=Redis"
dotnet format TripMate.slnx --verify-no-changes --no-restore --include <changed .cs files>
```
