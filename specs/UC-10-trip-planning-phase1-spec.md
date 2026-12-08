# UC-10 Lập lịch đợt 1: ưu tiên điểm khách chọn và chuyến nhiều ngày

Trạng thái: **đã duyệt** (09/12/2026). Phạm vi: Backend, Web, Mobile.
Mục ghi **(đề xuất)** là phần chưa được chốt, người duyệt có thể đổi.

## 1. Vì sao làm

Nhận xét về phần AI/lập lịch:

- Khách chọn 3 điểm xa nhau hoặc khó đi thì hệ thống không lập được lịch, dù thực tế đi được.
- Thời gian bị ràng buộc cứng, ví dụ 8 giờ không đủ cho 3 điểm xa.
- Ưu tiên số 1 là điểm khách muốn ghé. Hệ thống phải tự đánh giá thời gian và báo cho khách.
- Cần đi được chuyến dài ngày, qua đêm.

Nguyên nhân thấy trong code (đọc code, chưa chạy tái hiện):

| # | Nguyên nhân                                                                                                                       | Ở đâu                                             |
| - | ----------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------- |
| 1 | Điểm khách chọn nằm ngoài bán kính tìm kiếm thì cả yêu cầu bị từ chối                                              | `CreateSchedulingRequestCommandHandler`            |
| 2 | Sửa lịch cũng giới hạn theo bán kính đó                                                                                    | `ItineraryVersionService`                          |
| 3 | Web âm thầm bỏ điểm đã chọn nằm ngoài bán kính khi đổi khu vực khám phá                                            | `CreateSchedulingRequestForm.tsx`                  |
| 4 | Không vừa thời gian thì chỉ trả lỗi 422, không có phương án; web tự đoán số giờ cần thêm từ khu vực khám phá | `ItineraryGenerationService`, form web             |
| 5 | Chỉ khi sửa lịch mới được rút ngắn giờ tham quan 25% và biết thiếu bao nhiêu phút                                    | `ElasticVisitCompression`, `FixedOrderDiagnosis` |
| 6 | Lịch tối đa 16 giờ trong một ngày                                                                                             | `SchedulingRequest.MaxNewTripMinutes`              |

Về mục 6: trước commit `182e4b70`, chuyến tới 72 giờ được xếp như một khoảng liền. Giới hạn số điểm và sức đi theo ngày không được đặt lại, nên ngày thứ hai bị trống. Thiết kế này không được lặp lại lỗi đó.

## 2. Mục tiêu

- Điểm khách chọn luôn được ưu tiên hơn điểm hệ thống gợi ý.
- Không vừa thời gian thì khách nhận được các phương án đi được thật và tự chọn.
- Lập được chuyến tối đa **4 ngày 3 đêm**, mỗi ngày xếp riêng.

**Không làm trong đợt này:** gợi ý theo phong cách, điểm nổi tiếng, lý do chọn điểm, thời lượng tham quan, mức thông tin (đợt 2); luồng chọn POI từ trang chủ (đợt 3); gợi ý khách sạn, cào thêm dữ liệu khách sạn (đợt 4); train lại model.

**Coi là thất bại nếu:** hệ thống tự bỏ điểm khách chọn hoặc tự đổi giờ mà khách không biết; đưa ra phương án bấm vào lại báo lỗi; chuyến nhiều ngày có ngày trống trong khi còn điểm phù hợp; lịch một ngày đang chạy bị hỏng; client bản cũ không dùng được.

## 3. Ràng buộc

- Giữ bộ giải CSP hiện có, giữ giới hạn 16 giờ và 6 điểm tự chọn **mỗi ngày**.
- Database-first, không dùng EF migration. Migration chạy qua `db-migrate.yml`.
- Merge vào `develop` là deploy production, nên migration phải chạy trước khi merge.
- `POST /api/v1/scheduling-requests` giữ tương thích: trường mới đều tùy chọn.
- Giới hạn hiện có (3 lần tạo mỗi phút, cách nhau 15 giây) vẫn áp dụng cho việc tạo lịch.

## 4. Các cách đã cân nhắc

### 4.1. Cấu trúc chuyến nhiều ngày

| Cách                                                                         | Được                                                                                     | Mất                                                                                               |
| ----------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------- |
| **1. Mỗi ngày là một lịch, gộp thành một chuyến (đã chọn)** | Xem, sửa, đổi lộ trình, dẫn đường, offline của từng ngày gần như giữ nguyên | Phải làm thêm để nhóm áp dụng cho cả chuyến; chia sẻ, đánh giá vẫn theo từng ngày; chuyển điểm giữa các ngày là việc mới |
| 2. Một lịch có nhiều ngày                                                | Mô hình gọn; nhóm và chia sẻ bao cả chuyến                                          | Phải sửa mọi chỗ coi lịch là một khoảng liền, trên cả ba repo                           |
| 3. Không đổi database, suy ngày từ giờ đến                            | Ít sửa database                                                                           | Dễ lặp lại lỗi đã khiến lịch nhiều ngày bị gỡ                                          |

Chọn cách 1 vì ít rủi ro hỏng phần đang chạy.

### 4.2. Đưa phương án cho khách

| Cách                                                                | Nhận xét                                                  |
| -------------------------------------------------------------------- | ----------------------------------------------------------- |
| **Kiểm tra trước, chưa lưu, rồi mới tạo (đề xuất)** | Không tạo dữ liệu thừa; dùng lại được cho đợt 3 |
| Trả phương án kèm lỗi 422 khi tạo                             | Vướng thời gian chờ 15 giây khi khách gửi lại       |
| Tạo sẵn nhiều lịch nháp                                         | Rác trong danh sách lịch của khách                     |

## 5. Hành vi

### 5.1. Điểm khách chọn

- Không bị giới hạn bởi bán kính, ở mọi đường: tạo, sửa, tạo lại, đổi lộ trình.
- Bán kính chỉ giới hạn điểm hệ thống gợi ý thêm.
- Web và Mobile không tự bỏ điểm đã chọn.
- Không có đường đi tới một điểm thì nêu tên điểm đó (đã có).

### 5.2. Một ngày không đủ thời gian

Kiểm tra trước với riêng các điểm khách chọn (kèm giờ nghỉ). Vừa thì tạo lịch như hiện nay. Không vừa thì hiện:

```text
⚠ 3 địa điểm bạn chọn cần khoảng 10 giờ 30, nhiều hơn 8 giờ.

( ) Giữ giờ, tham quan nhanh hơn      (chỉ hiện khi đủ)
( ) Giữ đủ điểm, về muộn hơn          08:00 → 18:30
( ) Giữ đủ điểm, đi sớm hơn           06:00 → 16:30
( ) Giữ giờ, bớt điểm                 Bỏ C · [đổi điểm bỏ]
( ) Chia thành 2 ngày                 (khi đã có 5.3)
```

Quy tắc:

- Chỉ hiện phương án đã được bộ xếp lịch chạy thử thành công.
- Thứ tự: tham quan nhanh hơn, về muộn, đi sớm, bớt điểm, thêm ngày.
- Tham quan nhanh hơn: tối đa 25%, sàn 30 phút (ăn uống 35 phút), ghi rõ điểm nào bị rút.
- Về muộn: không quá 16 giờ tính từ giờ đi và không qua ngày hôm sau.
- Đi sớm: không sớm hơn 05:00 **(đề xuất)** và không ở quá khứ.
- Bớt điểm: đề xuất điểm giúp tiết kiệm nhiều nhất; khách đổi được. Bỏ một điểm chưa đủ thì đề xuất hai.
- Điểm đóng cửa đúng ngày đó hoặc đóng trước khi tới được thì nêu tên và giờ đóng cửa.
- Vượt ngân sách: phương án là tăng ngân sách (ghi số cần thêm) hoặc bớt điểm.
- Chưa lưu gì cho tới khi khách chọn. Dữ liệu đổi giữa lúc xem và lúc tạo thì kiểm tra lại và hiện phương án mới.

### 5.3. Chuyến nhiều ngày

- Khách nhập số ngày (1 đến 4), giờ mỗi ngày (mặc định 08:00–20:00, sửa được từng ngày **(đề xuất)**), nơi ở (không bắt buộc). Các ngày liên tiếp nhau.
- Nơi ở là một POI lưu trú. Ngày đầu đi từ điểm xuất phát về nơi ở; ngày giữa đi và về nơi ở; ngày cuối đi từ nơi ở tới điểm kết thúc. Không chọn nơi ở thì mọi ngày đi và về điểm xuất phát.
- Hệ thống tự chia điểm khách chọn: gom điểm gần nhau, tôn trọng giờ mở cửa theo thứ trong tuần, tối đa 6 điểm mỗi ngày, tránh dồn hết vào một ngày. Cả chuyến tối đa 6 × số ngày.
- Không lặp điểm giữa các ngày, kể cả khi tạo lại, thêm điểm hoặc xem gợi ý cho một ngày.
- Mỗi ngày tính giới hạn số điểm và sức đi riêng.
- AI xếp hạng chạy một lần cho cả chuyến, rồi chia cho các ngày.
- Ngân sách là của cả chuyến; mỗi ngày được dùng phần còn lại chia đều cho số ngày chưa xếp **(đề xuất)**.
- Không vừa thì đề nghị: kéo dài giờ ngày thiếu, thêm 1 ngày (nếu dưới 4), tham quan nhanh hơn, hoặc bớt điểm.
- Lưu tất cả các ngày trong một lần: không có chuyến lưu dở.
- Danh sách lịch hiện một mục "chuyến", bên trong là Ngày 1, 2, 3.
- Mở chuyến thì vào thẳng ngày hôm nay (theo giờ của chuyến); trước ngày đi thì vào Ngày 1 **(đề xuất)**.
- Chấp nhận một lần cho cả chuyến **(đề xuất)**.
- Dẫn đường, offline, chia sẻ lịch, đánh giá: theo từng ngày như hiện nay **(đề xuất)**. Mỗi ngày khách tự bấm bắt đầu dẫn đường.
- Chuyển điểm từ ngày này sang ngày khác: chưa làm trong đợt này **(đề xuất)**.

**Nhóm du lịch đi theo cả chuyến**

- Tạo nhóm và mời một lần, từ bất kỳ ngày nào. Sang ngày mới không tạo lại, không mời lại.
- Mỗi chuyến tối đa một nhóm đang hoạt động.
- Thành viên xem được mọi ngày. Chat nhóm và chia sẻ vị trí tiếp tục xuyên suốt.
- Lịch một ngày không thuộc chuyến nào: nhóm hoạt động như hiện nay.

### 5.4. Giờ ăn trưa (đề xuất)

- Lịch bao trọn khoảng 11:30–13:30 thì chừa 45 phút nghỉ trưa, bắt đầu trong khoảng 11:00–13:00. Bật sẵn, khách tắt được.
- Khách đã chọn quán ăn trong khung đó thì không thêm.
- Gộp với điểm nghỉ tự động để không nghỉ hai lần liền nhau.
- Là mục nghỉ không gắn địa điểm, chưa gợi ý quán.
- Một lượt tham quan dài trùm qua buổi trưa (phải chờ quá 30 phút mới tới 11:00 để nghỉ trước đó) thì không thêm: coi như ăn tại chỗ.

## 6. Thay đổi trong hệ thống

Tên endpoint, trường và bảng dưới đây là **(đề xuất)**.

**API**

| Endpoint                                               | Việc                                                                                                                                                                 |
| ------------------------------------------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `POST /api/v1/scheduling-requests/preview`           | Nhận cùng dữ liệu như tạo lịch; trả `feasible`, thời gian cần, danh sách phương án. Không lưu, không gọi AI. Giới hạn riêng 20 lần mỗi phút |
| `POST /api/v1/scheduling-requests`                   | Thêm `allowShorterVisits`, `lunchBreak`. Client không gửi thì giữ hành vi cũ (`false`)                                                                   |
| `POST /api/v1/trips/preview`, `POST /api/v1/trips` | Như trên cho chuyến 2–4 ngày; một `Idempotency-Key` cho cả chuyến, tính là một lần tạo                                                                 |
| `GET /api/v1/trips/{id}`                             | Thông tin chuyến và các ngày                                                                                                                                     |
| Danh sách và chi tiết lịch                         | Thêm `tripId`, `dayNo`, `dayCount`                                                                                                                             |

Mỗi phương án trả về gồm: loại, giá trị cần gửi lại khi tạo (giờ đi, số phút, danh sách điểm, cờ rút ngắn, số ngày) và tóm tắt để hiển thị.

**Dữ liệu**

- Bảng mới `planning.Trips`: chủ sở hữu, tên, ngày bắt đầu, số ngày, nơi ở, khóa chống gửi trùng, thời điểm tạo.
- `planning.Itineraries`: thêm `trip_id`, `day_no` (cho phép rỗng).
- `planning.SchedulingRequests`: lưu `allow_shorter_visits`, `lunch_break` để sửa và tạo lại dùng đúng lựa chọn.
- Khi sửa tạo ra phiên bản lịch mới, `trip_id` và `day_no` phải được giữ.
- Chuyến một ngày không tạo bản ghi `Trips`.
- `social.TravelGroups` giữ nguyên: nhóm vẫn trỏ tới một lịch, quyền xem suy ra qua `trip_id` của lịch đó. `ItineraryAccessService` hiện đã cho thành viên đi theo mọi phiên bản của một lịch; mở rộng cùng cách này ra mọi ngày của chuyến. Cần sửa theo: danh sách lịch của thành viên, danh sách hội thoại nhóm, màn theo dõi chuyến đang đi của Admin.

**Backend:** bỏ điều kiện bán kính cho điểm khách chọn; thêm phần tính phương án dùng lại `FixedOrderDiagnosis` và `ElasticVisitCompression`; thêm phần chia ngày. Đổi trong `Scheduling/Common`, `Csp` hoặc `Routing` phải tạo lại báo cáo so sánh bộ giải.

**Web và Mobile:** hộp phương án khi không đủ thời gian; ô số ngày, giờ từng ngày, nơi ở, nghỉ trưa; màn chuyến nhiều ngày; bỏ phần web tự đoán số giờ cần thêm.

**AI:** không đổi model. Mỗi ngày là một yêu cầu giải thích riêng trong hàng đợi nền.

## 7. Thứ tự giao (đề xuất)

| Phần | Nội dung                                          | Database                |
| ----- | -------------------------------------------------- | ----------------------- |
| 1a    | Mục 5.1, 5.2, 5.4 cho một ngày: BE, Web, Mobile | 2 cột mới             |
| 1b    | Mục 5.3: BE, Web, Mobile                          | Bảng `Trips`, 2 cột |

Mỗi phần theo thứ tự Backend, Web, Mobile, mỗi repo một PR. Phần 1b nằm sau cờ `Trips__Enabled` cho tới khi client sẵn sàng.

## 8. Tiêu chí nghiệm thu

1. Chọn 3 điểm trong đó có điểm ngoài bán kính: không còn bị từ chối vì bán kính.
2. 3 điểm cần hơn 8 giờ: thấy thời gian cần và ít nhất một phương án; chọn phương án nào cũng tạo được lịch.
3. Điểm đóng cửa: không đưa ra phương án "về muộn" vô ích.
4. Không chọn gì thì không có lịch nào được lưu.
5. Chuyến 4 ngày: mỗi ngày nằm trong giờ của ngày đó, không lặp điểm, không ngày nào trống khi còn điểm phù hợp, đủ mọi điểm khách chọn.
6. Sửa hoặc đổi lộ trình một ngày: ngày đó vẫn thuộc chuyến.
7. Client cũ gọi API hiện có: kết quả như trước, ngoại trừ điểm tự chọn ngoài bán kính nay được chấp nhận.
8. Nhóm tạo ở Ngày 1: thành viên xem được Ngày 2 trở đi và chat tiếp trong cùng nhóm, không cần mời lại. Người ngoài nhóm không xem được ngày nào.
9. Kiểm tra dữ liệu trên Azure SQL, không dùng database local.

## 9. Cần đo khi làm

- Thời gian tạo chuyến 4 ngày. Mobile hiện bỏ chờ sau 30 giây.
- Số lần gọi Mapbox cho một lần xem trước và một lần tạo chuyến.

## 10. Để người làm quyết

Thuật toán chia ngày (miễn đạt mục 5.3), cách thử tổ hợp bớt điểm, cấu trúc lớp, bố cục chi tiết màn hình, mã lỗi.
