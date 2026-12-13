# UC-10 đợt 1b: chuyến nhiều ngày (tối đa 4 ngày 3 đêm)

Trạng thái: **đã duyệt** (13/12/2026), gồm cả phần bổ sung cùng ngày theo góp ý khi duyệt. Phạm vi: Backend, Web, Mobile.

Nối tiếp `UC-10-trip-planning-phase1-spec.md` mục 5.3 (duyệt 09/12). Spec này thay phần 1b của spec đó, theo các quyết
định sau ngày duyệt.

## 1. Mục đích

Khách lập được chuyến 2–4 ngày, qua đêm, mỗi ngày là một lịch đầy đủ, điểm khách chọn được ưu tiên.

**Coi là thất bại nếu:** hệ thống tự bỏ điểm khách chọn mà khách không biết; có ngày trống trong khi còn điểm phù
hợp; một điểm xuất hiện ở hai ngày; chuyến lưu dở; lịch một ngày đang chạy hoặc client bản cũ bị hỏng.

## 2. Đã chốt

- Mỗi ngày là một lịch, gộp thành một chuyến.
- Một ngày không đủ giờ thì **vẫn tạo bản nháp và cảnh báo**, như lịch một ngày hiện nay (không dùng hộp phương án).
- Mỗi ngày mặc định 08:00–20:00, sửa được từng ngày. Tối đa 6 điểm khách chọn mỗi ngày.
- Ngân sách là của cả chuyến; phần còn lại chia đều cho các ngày chưa xếp.
- Chấp nhận một lần cho cả chuyến; mở chuyến thì vào ngày hôm nay (trước ngày đi thì Ngày 1).
- Dẫn đường, offline, chia sẻ lịch, đánh giá: theo từng ngày. Chưa chuyển điểm giữa các ngày.
- Một nhóm du lịch đi theo cả chuyến.

## 3. Hiện trạng liên quan

- Các phiên bản của một lịch được nhận ra bằng chung `SchedulingRequestId` (`ItineraryAccessService`, danh sách lịch).
- Địa điểm lưu trú đã có cách nhận biết: `PlanningPoiEligibility.AccommodationPoiIds` (danh mục lưu trú hoặc có dịch
  vụ khách sạn). Chúng không được xếp làm điểm tham quan.
- Một lần tạo lịch một ngày tốn khoảng 2.664 element Mapbox (đo 13/12).

## 4. Các cách đã cân nhắc

| Gắn lịch vào chuyến | Được | Mất |
| --- | --- | --- |
| **`trip_id`, `day_no` trên `SchedulingRequests` (chọn)** | Mọi phiên bản của một ngày tự thuộc chuyến | Truy vấn đi qua request |
| `trip_id`, `day_no` trên `Itineraries` (spec đợt 1) | Đọc trực tiếp | Mọi chỗ tạo phiên bản mới phải chép hai cột; quên là ngày đó rời chuyến |

| Bảng khoảng cách của chuyến | Được | Mất |
| --- | --- | --- |
| **Một bảng mỗi ngày, tối đa 25 điểm (chọn)** | Khoảng 625 element mỗi ngày, 2.500 cho 4 ngày | Mỗi ngày ít địa điểm gợi ý để chọn hơn (khoảng 17, hiện nay 40) |
| Mỗi ngày như một lịch đơn | Gợi ý phong phú như hiện nay | Khoảng 10.700 element cho 4 ngày |
| Một bảng chung cả chuyến | Gợi ý linh hoạt giữa các ngày | Bảng lớn phải tách hơn 10 request, khó giữ mỗi ngày đủ điểm |

## 5. Hành vi

### 5.1. Nhập chuyến

- Ngày bắt đầu, số ngày 2–4, liên tiếp. Một ngày vẫn dùng API tạo lịch hiện có.
- Giờ mỗi ngày: 60 phút đến 16 giờ, không qua ngày hôm sau; ngày đầu không ở quá khứ.
- Điểm khách chọn: tối đa 6 × số ngày.
- Nơi ở (không bắt buộc): một địa điểm lưu trú.

| Ngày | Đi từ | Về |
| --- | --- | --- |
| Đầu | điểm xuất phát | nơi ở |
| Giữa | nơi ở | nơi ở |
| Cuối | nơi ở | điểm kết thúc, không chọn thì điểm xuất phát |

Không chọn nơi ở: mọi ngày đi và về điểm xuất phát; ngày cuối về điểm kết thúc nếu có.

### 5.2. Chia ngày và xếp

1. Lấy ứng viên và xếp hạng AI **một lần** cho cả chuyến.
2. Chia điểm khách chọn vào các ngày: gom điểm gần nhau (đường chim bay), đúng giờ mở cửa theo thứ trong tuần, tối đa
   6 mỗi ngày, không dồn một ngày.
3. Chia địa điểm gợi ý để không ngày nào dùng chung điểm.
4. Xếp từng ngày bằng bộ xếp một ngày hiện có, gồm nghỉ trưa, điểm nghỉ và bản nháp vượt giờ tới 24:00.
5. Ngày nào không chứa nổi điểm của nó thì **thử chuyển sang ngày khác trước**; không ngày nào chứa được mới liệt kê
   là chưa xếp được.
6. Ba pha, **không giữ giao dịch database trong lúc gọi AI, Mapbox hoặc chạy bộ xếp**:
   1. *Giữ chỗ* (giao dịch ngắn): khóa theo (khách, `Idempotency-Key`), tạo bản ghi `Trips` trạng thái `Processing` kèm
      chủ sở hữu và hạn giữ chỗ.
   2. *Tính* (ngoài giao dịch): bước 1–5 cho mọi ngày.
   3. *Lưu* (một giao dịch): kiểm tra mình còn giữ chỗ, ghi mọi request, lịch và điểm, chuyển `Trips` sang `Completed`.

   Gửi trùng cùng `Idempotency-Key`, làm như API tạo lịch hiện có: khác nội dung thì báo
   `IdempotencyKeyPayloadMismatch`; đã `Completed` hoặc `Failed` thì trả lại đúng kết quả đó; đang `Processing` còn hạn
   thì chờ rồi trả kết quả của lần đầu, không tính lại; hết hạn thì nhận lại chỗ. Chỉ bên đang giữ chỗ mới lưu được,
   nên không bao giờ có hai chuyến hay hai bộ lịch.

   Lỗi ở bất kỳ ngày nào thì **không lưu ngày nào**, lỗi ghi số ngày; chỉ còn bản ghi `Trips` trạng thái `Failed`, không
   hiện trong danh sách và `GET /trips/{id}` trả 404.

### 5.3. Sau khi tạo

- Mỗi ngày sửa, tạo lại, thêm điểm, đổi lộ trình như một lịch đơn.
- Mọi đường đó **loại các điểm đang dùng ở ngày khác**. Khách tự chọn một điểm đã có ở ngày khác thì bị từ chối với mã
  `trip.place_used_on_another_day`, thông báo ghi ngày nào.
- Ngân sách của ngày là phần đã chia lúc tạo.
- Chấp nhận một ngày bằng API hiện có sẽ **chấp nhận cả chuyến**: không cần API mới, client cũ vẫn đúng.
  - Ngày được gọi giữ quy tắc hiện nay: Draft thành Active; đã Active thì không đổi; Completed hoặc Cancelled thì báo
    lỗi và **không ngày nào bị đổi**.
  - Ngày anh em: **chỉ** ngày có bản hiện hành là Draft mới thành Active. Ngày Active, Completed, Cancelled được bỏ qua,
    không phải lỗi (ví dụ Ngày 1 đã Completed, khách sửa rồi chấp nhận lại Ngày 3).
  - Gọi trên ngày đã Active vẫn chấp nhận các ngày anh em còn Draft.
  - Tất cả trong một giao dịch.
- Mọi thao tác ghi lịch thuộc chuyến (sửa, tạo lại, chấp nhận, chấp nhận hoặc từ chối đổi lộ trình) dùng **một khóa
  chung ở mức chuyến** thay cho khóa theo từng lịch (`ItineraryMutationLockResource`), không trùng không gian với khóa
  của lịch đơn. Kiểm tra "điểm đã dùng ở ngày khác" nằm trong khóa, nên hai ngày sửa song song không lấy trùng điểm và
  chấp nhận không bị deadlock.

### 5.4. Nhóm du lịch

- Tạo nhóm và mời một lần, từ bất kỳ ngày nào. Mỗi chuyến tối đa một nhóm đang hoạt động, database chặn (mục 6).
- Thành viên xem được mọi ngày; chat và chia sẻ vị trí xuyên suốt.
- Phải sửa cùng: quyền xem lịch, danh sách lịch của thành viên, danh sách hội thoại, tạo nhóm, rời nhóm và xóa thành
  viên (chặn khi đang dẫn đường ở **bất kỳ ngày nào**), màn theo dõi chuyến của Admin.

## 6. Dữ liệu

Toàn bộ nằm trong PR 1, để các PR sau không cần migration nữa. Mọi thay đổi trên bảng cũ là cột rỗng được.

**`planning.Trips` (mới)**

| Cột | Ghi chú |
| --- | --- |
| `trip_id`, `traveler_user_id`, `created_at` | |
| `title` | rỗng được |
| `start_date`, `day_count` | `day_count` 2–4 |
| `time_zone_id` | mặc định `Asia/Ho_Chi_Minh`; "ngày hôm nay" của chuyến tính theo cột này, không phụ thuộc Ngày 1 |
| `lodging_poi_id`, `budget` | rỗng được |
| `idempotency_key`, `request_hash` | duy nhất theo (`traveler_user_id`, `idempotency_key`) |
| `status`, `generation_owner_id`, `generation_lease_expires_at`, `generation_attempt`, `failure_code`, `failure_message`, `completed_at` | giữ chỗ ở mục 5.2 bước 6, cùng quy tắc với `SchedulingRequests` |
| `mandatory_poi_ids_json` | toàn bộ điểm khách chọn; "chưa xếp được" = danh sách này trừ các điểm đang có trong lịch của chuyến |

**`planning.SchedulingRequests`:** thêm `trip_id`, `day_no`. Ràng buộc:
`(trip_id IS NULL AND day_no IS NULL) OR (trip_id IS NOT NULL AND day_no IS NOT NULL AND day_no BETWEEN 1 AND 4)`.
Điều kiện `day_no IS NOT NULL` là bắt buộc: SQL Server cho qua khi CHECK ra UNKNOWN, nên thiếu nó thì `trip_id` có giá
trị mà `day_no` rỗng vẫn được lưu. Duy nhất theo (`trip_id`, `day_no`) khi có chuyến. Mỗi ngày một request, khóa chống
gửi trùng suy ra từ khóa của chuyến và số ngày.

**`social.TravelGroups`:** thêm `trip_id`; duy nhất theo `trip_id` với nhóm `status = 'Active'`. Chọn cột thay vì join
qua `SchedulingRequest.TripId` cộng khóa ứng dụng, vì database tự chặn được nhóm thứ hai và truy vấn quyền xem chỉ so
`trip_id`. Lịch đơn giữ hành vi hiện nay (`trip_id` rỗng, không thêm ràng buộc).

Lịch một ngày không tạo bản ghi `Trips`.

## 7. API (tên là đề xuất)

| Endpoint | Việc |
| --- | --- |
| `POST /api/v1/trips` | Tạo chuyến 2–4 ngày; `Idempotency-Key`; tính là một lần tạo cho giới hạn tần suất |
| `GET /api/v1/trips/{id}` | Thông tin chuyến và từng ngày: số ngày, ngày, lịch hiện hành, trạng thái, phút trễ, điểm chưa xếp được |
| `GET /api/v1/itineraries`, `/{id}` | Thêm `tripId`, `dayNo`, `dayCount` |
| `GET /api/v1/itineraries?groupTrips=true` | Mỗi chuyến một dòng; không gửi thì như hiện nay |

Không làm `trips/preview` (khác spec đợt 1): đã theo cách tạo bản nháp rồi mới chỉnh.

Bật bằng cờ `Trips__Enabled`, mặc định tắt. Tắt thì `POST /trips` trả 404.

## 8. Web và Mobile

- Form: số ngày, giờ từng ngày, nơi ở; nghỉ trưa như hiện có.
- Màn chuyến: tab Ngày 1…N, mỗi ngày dùng lại màn lịch hiện có; cảnh báo vượt giờ theo ngày.
- Danh sách lịch dùng `groupTrips=true`.
- Mobile hiện bỏ chờ sau 30 giây: đo thời gian tạo chuyến 4 ngày; vượt thì nâng thời gian chờ cho riêng API này.

## 9. Thứ tự giao

| PR | Nội dung |
| --- | --- |
| BE 1 | Chỉ migration, rollback, file schema và test SQL của migration. Merge rồi chạy `db-migrate` ngay |
| BE 2 | Tạo và đọc chuyến (sau cờ) |
| BE 3 | Không lặp điểm khi sửa một ngày, chấp nhận cả chuyến |
| BE 4 | Nhóm du lịch cho cả chuyến |
| Web, Mobile | Sau BE 2–4, rồi bật cờ |

Ghi nhớ cho BE 3: khi khách chủ động xóa một điểm bắt buộc lúc sửa ngày, cập nhật `Trips.mandatory_poi_ids_json` cùng lúc (tương tự `KeepOnlyMandatoryPois`), để điểm khách tự xóa không hiện thành "chưa xếp được".

Tách migration vì code đọc cột mới mà database chưa có thì mọi truy vấn lịch trên production lỗi.

## 10. Tiêu chí nghiệm thu

1. Chuyến 4 ngày: mỗi ngày trong giờ của ngày đó hoặc có cảnh báo vượt giờ; không lặp điểm; không ngày nào trống khi
   còn điểm phù hợp; mọi điểm khách chọn được xếp hoặc được liệt kê là chưa xếp được.
2. Sửa, tạo lại, đổi lộ trình một ngày: ngày đó vẫn thuộc chuyến, không lấy điểm của ngày khác.
3. Nhóm tạo ở Ngày 1: thành viên xem được mọi ngày; người ngoài nhóm không xem được ngày nào.
4. Gửi lại cùng `Idempotency-Key`, kể cả hai request đồng thời, chỉ có một chuyến và chỉ tính Mapbox một lần.
5. Client cũ: các API hiện có trả kết quả như trước; thấy chuyến như nhiều lịch riêng.
6. Tạo chuyến 4 ngày không phải chuyển điểm giữa các ngày tốn không quá 3.000 element (đo bằng log
   `Mapbox matrix call`). Mỗi lần chuyển điểm có thể tốn thêm tối đa một bảng của ngày nhận.
7. Kiểm tra dữ liệu trên Azure SQL.
8. Chấp nhận lại Ngày 3 khi Ngày 1 đã Completed không báo lỗi và không đổi Ngày 1.
9. Sửa hai ngày cùng lúc không tạo ra điểm trùng.

## 11. Ngoài phạm vi

Chuyển điểm giữa các ngày, thêm hoặc bớt ngày sau khi tạo, xóa cả chuyến, gợi ý khách sạn, chia sẻ và đánh giá cả
chuyến.

## 12. Để người làm quyết

Thuật toán chia ngày (miễn đạt mục 5.2), cách chia địa điểm gợi ý, cấu trúc lớp, bố cục màn hình.