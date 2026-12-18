# UC-10 Bản nháp vượt giờ, chỉnh phút từng điểm, chèn điểm "Mới" dọc đường

Trạng thái: **đã chốt hết câu hỏi, chờ duyệt bản cuối** (12/12/2026). Phạm vi: Backend, Web, Mobile. Thay cho mục 5.2 "hộp phương án
trước khi tạo" của `specs/UC-10-trip-planning-phase1-spec.md` (cách A). Gộp phần 1c (tìm điểm dọc đường).
Bản mô phỏng: https://claude.ai/artifact/HwS3devC2ZFx2tBc18r25E

## 1. Vì sao làm

Ví dụ thật trên production (12/12): KTX ĐH FPT, 06:00, 8 giờ, xe máy; Cầu Vàng + Đền Lĩnh Chúa Linh Từ + Highlands
Coffee Bà Nà. Web báo "Không thể xếp lịch với các ràng buộc hiện tại" và gợi ý "Tăng lên 10 giờ" (Web tự đoán, bấm
vẫn lỗi). Người dùng không thấy lịch, không biết điểm nào làm vượt giờ, không tự sửa được.

Người dùng muốn: **xem bản nháp trước rồi tự điều chỉnh**, quyền quyết định thuộc về họ.

## 2. Mục tiêu

- Bấm "Tạo lịch" thì luôn có bản nháp để xem, kể cả khi các điểm đã chọn cần nhiều giờ hơn khung giờ.
- Người dùng thấy rõ trễ bao nhiêu, tự gõ số phút ở từng điểm, xếp lại và thấy kết quả ngay.
- Thời gian dư sau khi chỉnh được lấp bằng điểm tiện đường hợp sở thích, có nhãn "Mới".
- Vượt giờ vẫn được chấp nhận lịch.

**Coi là thất bại nếu:** hệ thống tự bỏ điểm người dùng chọn mà không nói; lịch kéo qua 24:00; điểm "Mới" không hợp
sở thích hoặc phải đi vòng xa; điểm "Mới" đã bỏ lại bị chèn lại; client cũ hỏng.

## 3. Đã chốt (12/12)

| # | Quyết định |
| --- | --- |
| D1 | "Tạo lịch" luôn ra bản nháp khi các điểm đã chọn vượt khung giờ. |
| D2 | Bản nháp hiện cảnh báo: giờ về, số phút trễ so với khung giờ; kèm gợi ý nhanh của 1a (về muộn, bỏ điểm). |
| D3 | Người dùng **tự gõ số phút** ở từng điểm, không dùng quy tắc rút 25% của 1a. Bấm "Xếp lại lịch" để tính lại. |
| D4 | Sau khi xếp lại, nếu dư **từ 60 phút** thì **tự chèn** điểm gợi ý, gắn nhãn **"Mới"**; bỏ bằng ×; điểm đã bỏ không bị chèn lại. Điểm người dùng chọn không bao giờ bị đụng. |
| D5 | Điểm "Mới" lấy **dọc đường đi** (1c), mở rộng sang đoạn sau **cho tới khi lấp đủ giờ dư** (câu 5 = b). |
| D6 | Dọc đường chỉ đổi **chỗ tìm**; điểm vẫn **xếp hạng theo sở thích và hành vi** như hiện nay (sở thích đã lưu, điểm thả tim, điểm bỏ vì "không thích" thì 14 ngày không gợi ý lại); vẫn phải mở cửa, vừa ngân sách, không trùng, không phải khách sạn. |
| D7 | Lịch được vượt khung giờ nhưng **không qua 24:00** (giờ địa phương của ngày đi). Không áp trần 16 giờ cho phần vượt. Điểm không xếp vừa trước 24:00 vào danh sách "Không xếp được". |
| D8 | **Vượt giờ vẫn cho "Chấp nhận"**. |

## 4. Hiện trạng (develop `d65afdd7`)

- Tạo lịch: các điểm đã chọn không vừa thì `422 planning.constraints_infeasible` (`ItineraryGenerationService`:
  "The mandatory locations cannot fit within the selected time…"). Không lưu gì.
- Sửa lịch (`PUT …/items`, `AdjustItineraryItemsCommand`): khi chỉ vượt giờ (`ExceedsEndTime`), đã tự kéo dài đúng số
  phút trễ, tối đa `MaxNewTripMinutes` = 16 giờ (`ItineraryVersionService.CreateAdjustedVersionAsync`). Có nén thời
  gian tham quan (`ElasticVisitCompression`).
- `ItineraryItem.StayDurationMinutes` đã có, nhưng luôn lấy từ `PointOfInterest.AverageVisitDurationMinutes` (hoặc bản
  nén); `ItineraryStop` chỉ có `PoiId` và phương tiện, người dùng không đặt được số phút.
- Chấp nhận (`AcceptItineraryCommand`) không kiểm tra giờ.
- Điểm gợi ý thêm chỉ lấy trong vòng tròn `searchRadiusKm` quanh khu vực khám phá
  (`ItineraryVersionService`, `RelevantPoiQuery`), xếp hạng bằng `TravelerPreferenceScoring` + hồ sơ hành vi.
- Preview 1a (`POST /scheduling-requests/preview`) có sẵn các phương án về muộn, đi sớm, bớt điểm, tăng ngân sách.

## 5. Hành vi

### 5.1. Tạo lịch khi vượt giờ (D1, D7)

1. Xếp như hiện nay. Vừa khung giờ thì giữ nguyên hành vi cũ.
2. Các điểm đã chọn không vừa **chỉ vì thời gian** (`ExceedsEndTime`): xếp lại **chỉ với các điểm đã chọn** (không thêm
   điểm gợi ý), cửa sổ kéo tới **24:00** của ngày đi. Lưu bản nháp này như một lịch bình thường.
3. Vẫn không vừa trước 24:00: bỏ ít điểm nhất để vừa (ưu tiên giữ ★ điểm chính, thứ tự bỏ theo phương án
   `DropPlaces` của preview), lưu bản nháp với các điểm còn lại; các điểm bị bỏ là **"Không xếp được"**, vẫn nằm trong
   `mandatoryPoiIds` của yêu cầu.
4. Lý do khác vẫn trả lỗi như hiện nay: điểm không khả dụng, khách sạn, không có đường, đóng cửa cả ngày, vượt ngân sách.
5. Không dùng `allowShorterVisits` tự động. Người dùng tự chỉnh phút (5.3).

### 5.2. Thông tin vượt giờ trên bản nháp (D2)

Chi tiết lịch trả thêm (tính khi đọc, không lưu):

```json
"overflow": {
  "windowEndUtc": "2026-12-12T07:00:00Z",
  "plannedReturnUtc": "2026-12-12T11:15:00Z",
  "lateMinutes": 255,
  "unplacedPoiIds": [3801]
}
```

- `windowEndUtc` = `startAt + availableMinutes` của yêu cầu. `plannedReturnUtc` = giờ về điểm cuối.
- `lateMinutes` = 0 khi vừa. `unplacedPoiIds` = điểm đã chọn không có trong lịch (5.1 bước 3).
- Không có `overflow` cũ: client hiểu là vừa khung giờ (client cũ không hỏng).

### 5.3. Chỉnh phút từng điểm (D3)

- `ItineraryStop` (body của `PUT /itineraries/{id}/items`) thêm `stayMinutes` (tùy chọn, 15–600).
  Có giá trị: điểm đó ở đúng số phút này, **không bị nén**. Không gửi: như hiện nay.
- Lưu vào `ItineraryItem.StayDurationMinutes` và đánh dấu `IsStayCustom = true`. Lần sửa sau, client gửi lại số phút
  đã tự đặt; tạo lại lịch (`regenerate`) giữ các số phút tự đặt.
- Xếp lại theo luật 5.1 (vượt giờ vẫn lưu, không qua 24:00). Bỏ trần 16 giờ của đường sửa lịch; giới hạn là 24:00.
- Phiên bản lịch mới như mọi lần sửa (giữ `Idempotency-Key`, khóa khi đang dẫn đường).

### 5.4. Gợi ý điểm dọc đường khi dư giờ (opt-in, tôn trọng DiversityCaps)

Khi bản nháp (`Draft`) chưa trễ và còn dư `windowEndUtc − plannedReturnUtc >= 60` phút:

1. Không tự động chèn điểm vào lịch trình khi tạo hoặc sửa lịch (`PUT /items` chỉ giữ các điểm người dùng chọn).
2. Client gọi `GET /api/v1/itineraries/{id}/suggestions?kind=Fill` để lấy danh sách ứng viên **dọc đường** (5.5), xếp hạng theo sở thích và hành vi (D6), **áp dụng giới hạn đa dạng `DiversityCaps`** (tính cả các điểm đã có trong lịch như điểm bắt buộc), bỏ các điểm đã có, đã bỏ trong yêu cầu này (`fillDismissedPoiIds`), khách sạn, quán ăn uống.
3. Mô phỏng lần lượt theo hạng để giữ các điểm thực sự nhét vừa trước `windowEndUtc` (tối đa 5 gợi ý), trả về kèm `spareMinutes`, `insertIndex`, `stayDurationMinutes`.
4. Client hiển thị thông báo cho người dùng chọn điểm muốn thêm (hoặc từ chối); khi đồng ý, client chèn theo `insertIndex` và gọi `PUT /itineraries/{id}/items`.
5. Không gợi ý khi lịch đang vượt giờ (`lateMinutes > 0`) hoặc không còn ở trạng thái `Draft`.

### 5.5. Tìm điểm dọc đường (D5)

- Tuyến = xuất phát → các điểm theo thứ tự lịch → điểm về. Mỗi đoạn là một "tầng".
- Ứng viên của một đoạn: điểm cách **đường thẳng nối hai đầu đoạn** không quá **2 km** (đo trên dữ liệu Đà Nẵng rồi
  chỉnh; cấu hình Admin).
- Lấy đoạn đầu tiên trước; chưa đủ lấp giờ dư thì thêm đoạn kế tiếp, tới hết tuyến (câu 5 = b).
- Giữ trần **40 ứng viên** cho ma trận đường đi (không tăng chi phí Mapbox).
- Vòng tròn `searchRadiusKm` **không** dùng cho bước này; vẫn dùng cho điểm gợi ý lúc tạo lịch thường.

### 5.6. Chấp nhận khi vượt giờ (D8)

Giữ như hiện nay: chấp nhận không kiểm tra giờ. Thêm test để giữ hành vi này.

### 5.7. Việc nhỏ kèm theo

- `GET /points-of-interest/search`: cho gửi vị trí **không kèm** `radiusKm` với mọi người dùng (xếp gần trước, không
  giới hạn), để tab Tìm kiếm của "Điểm nhất định ghé" tìm được điểm xa (quyết định 5 của phase 1).

## 6. Thay đổi trong hệ thống

**Database** (migration, additive, chạy lại được):
- `planning.ItineraryItems`: `is_stay_custom BIT NOT NULL DEFAULT 0`, `added_by_fill BIT NOT NULL DEFAULT 0`.
- `planning.SchedulingRequests`: `fill_dismissed_poi_ids_json NVARCHAR(MAX) NULL`.

**Backend:**
- Tạo lịch: nhánh vượt giờ (5.1) trong `CreateSchedulingRequestCommandHandler` / `ItineraryGenerationService`.
- `ItineraryStop.StayMinutes`; `ItineraryVersionService` dùng số phút tự đặt, bỏ nén cho điểm đó, giới hạn 24:00.
- Bộ chèn "Mới" (5.4) + tìm dọc đường (5.5), dùng lại `TravelerPreferenceScoring`, hồ sơ hành vi, kiểm tra giờ mở cửa và
  ngân sách hiện có.
- `ItineraryDetailResponse`: `overflow`, và mỗi mục thêm `isStayCustom`, `addedByFill`.
- Validator search (5.7).
- Tài liệu API cho client: `docs/UC-10-draft-overflow-api-contract.md`.

**Web và Mobile:**
- Bỏ lỗi chặn + nút "Tăng lên N giờ" (Web) khi tạo lịch vượt giờ; mở bản nháp.
- Bản nháp: thanh cảnh báo (giờ về, trễ bao lâu, danh sách "Không xếp được"); gợi ý nhanh từ preview 1a (về muộn tới…,
  bỏ điểm…); ô số phút ở từng điểm + nút "Xếp lại lịch"; nhãn "Mới" + × trên điểm `addedByFill`; nút "Chấp nhận" luôn
  bấm được, ghi "Chấp nhận (về trễ …)" khi còn trễ.
- Công tắc "Nghỉ trưa 45 phút" (gửi `lunchBreak`, mặc định tắt). Mobile hiện mục "Nghỉ ăn trưa" (Web đã có).
- Tab Tìm kiếm của "Điểm nhất định ghé": không gửi `radiusKm`, hiện km.

## 7. Thứ tự giao

Backend → Web và Mobile song song. Mỗi repo một PR. Migration chạy trên Azure trước khi merge Backend.

## 8. Tiêu chí nghiệm thu

1. Ví dụ ở mục 1 (Highlands 480 phút, nay 30 phút; dùng điểm thử 480 phút): tạo lịch ra **bản nháp**, `lateMinutes` > 0,
   không lỗi 422.
2. Chọn quá nhiều điểm, đi 18:00: lịch không có mục nào sau 24:00; điểm không vừa nằm trong `unplacedPoiIds`.
3. Sửa một điểm từ 480 xuống 45 phút: phiên bản mới có điểm đó 45 phút, `isStayCustom = true`, giờ về tính lại.
4. Sau bước 3 dư ≥ 60 phút: có điểm `addedByFill = true`, nằm dọc tuyến (≤ 2 km), lịch về trước `windowEndUtc`.
5. Người dùng thích "Tâm linh": trong các ứng viên dọc đường có chùa và quán bar, chùa được chèn trước.
6. Bỏ một điểm "Mới": nó không quay lại ở các lần sửa sau của yêu cầu đó.
7. Lịch còn trễ: chấp nhận thành công.
8. Điểm đóng cửa cả ngày, khách sạn, vượt ngân sách: vẫn báo lỗi như hiện nay.
9. Client cũ (không gửi `stayMinutes`, không đọc `overflow`): tạo, sửa, chấp nhận như trước, trừ trường hợp vượt giờ nay
   ra bản nháp thay vì 422.
10. Tab Tìm kiếm "Điểm nhất định ghé" tìm được Bà Nà Hills từ điểm chính cách 25 km.
11. Kiểm tra dữ liệu trên Azure SQL.

## 9. Ngoài phạm vi

Chuyến nhiều ngày (1b); hệ thống tự đề xuất thời lượng hợp lý (đợt 2); gợi ý quán ăn trong bước chèn "Mới"; đổi thứ tự
các điểm đã chọn để lấp giờ.

## 10. Để người làm quyết

Cách đo khoảng cách tới đoạn đường, cấu trúc lớp, mã lỗi, bố cục chi tiết màn hình.

## 11. Đã chốt thêm (12/12)

1. **Bỏ trần 16 giờ khi sửa lịch** (5.3): cả tạo và sửa lịch chỉ giới hạn ở 24:00 (D7). Ví dụ đi 06:00 được kéo tới 23:00.
2. **Khi nào chèn "Mới"** (5.4): chỉ sau khi tạo lịch và sau thao tác làm giảm thời gian (giảm số phút, bỏ một điểm đã
   chọn). Không chèn khi mở lịch, không chèn sau khi bỏ một điểm "Mới".
