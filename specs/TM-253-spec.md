# TM-253: Phiếu xác nhận dịch vụ và giao xe tận nơi

Jira: https://tripmate-capstone.atlassian.net/browse/TM-253
Base: `origin/develop` @ `bc4902d8`
Liên quan: TM-231 (Unified Service Booking), Web PR #332.

| Phần | Trạng thái |
|---|---|
| A. Phiếu xác nhận | **Đã chốt 17/12/2026**, người duyệt: Mai Nguyễn Tiến Đạt. Không đổi database. |
| B. Giao xe tận nơi | **Đề xuất, chưa duyệt.** Cần migration database, chưa được code. |

## 1. Vấn đề

Sau khi nhà cung cấp chấp nhận một yêu cầu dịch vụ (TM-231), traveler chỉ thấy trạng thái thay đổi.
`TravelerServiceBooking` chỉ trả nhãn địa điểm `FulfilmentLocationLabel`, và Web không hiển thị nhãn này. API không trả về:
- cách liên hệ nhà cung cấp;
- hướng dẫn nhận xe;
- chính sách hủy và tiền cọc;
- toạ độ để mở bản đồ;
- thông tin liên hệ và ghi chú mà traveler đã gửi.

Traveler cũng không chọn được giao xe tận nơi. Ghi chú nhanh "Giao xe tận nơi" trên Web chỉ là văn bản tự do.

## 2. Phần A: Phiếu xác nhận (đã chốt)

### 2.1 Contract

Áp dụng cho `GET /api/v1/traveler/service-booking-requests` và `GET /api/v1/traveler/service-booking-requests/{bookingId}`.
`TravelerServiceBooking` được thêm các trường dưới đây, ở cuối record. Tất cả đều nullable, nên client cũ không bị ảnh hưởng.

| Trường | Nguồn | Khi nào có giá trị |
|---|---|---|
| `providerContactPhone`, `providerContactEmail` | `ServiceProvider.ContactPhone` / `ContactEmail` | Chỉ khi `ShowsProviderContact` đúng (xem §2.2). Các trường hợp khác là `null`. |
| `pickupOrArrivalInstructions`, `cancellationPolicySummary`, `refundableDepositAmount` | `CommercialService` | Luôn có. Đây là điều khoản công khai, trang chi tiết dịch vụ đã hiển thị. |
| `locationAddress`, `locationLatitude`, `locationLongitude` | POI của dịch vụ (`Service.PoiId`) | Chỉ khi dịch vụ có gắn POI. Dịch vụ không gắn POI dùng `fulfilmentLocationLabel`. |
| `contactName`, `contactPhone`, `contactEmail`, `specialRequest` | `ServiceBooking` | Luôn có. Đây là dữ liệu của chính traveler. |

### 2.2 Quy tắc

- **CS-01:** Thông tin liên hệ của nhà cung cấp chỉ được trả về khi booking ở một trong các trạng thái sau:
  - `AwaitingPayment`, `Confirmed` hoặc `Completed`;
  - `Cancelled` với `AmountPaid > 0`, vì traveler cần liên hệ để nhận hoàn tiền.

  Các trạng thái `PendingConfirmation`, `Rejected`, `Expired`, `PaymentExpired`, `NoShow` và `Cancelled` chưa trả tiền đều trả `null`.
- **CS-02:** Phiếu xác nhận không phải hoá đơn tài chính. Hoá đơn VAT do nhà cung cấp xuất, vì tiền đi thẳng tới nhà cung cấp (TM-231 D1).
- **CS-03:** Số tiền trên phiếu đọc từ các trường đã có: `estimatedAmount`, `amountDueOnline`, `amountPaid`, `refundableDepositAmount`. Client chỉ được trừ để ra phần còn phải trả tại chỗ, không tự tính giá.

### 2.3 Client

- **Web** (`/services/requests`): mục "Phiếu xác nhận" trong thẻ của booking ở trạng thái `AwaitingPayment`, `Confirmed` hoặc `Completed`. Mục này có link Google Maps (dùng toạ độ, hoặc tìm theo nhãn địa điểm) và nút In/Lưu PDF.
- **Mobile:** khối thông tin tương tự trên trang yêu cầu dịch vụ, có thêm nút gọi điện và mở bản đồ.

### 2.4 Kiểm thử

Test unit trong `CommercialServiceBookingHandlerTests.Tm253Confirmation.cs`:
- booking đã chấp nhận mang đủ thông tin;
- booking đã xác nhận vẫn giữ thông tin liên hệ;
- booking pending và booking bị từ chối không lộ thông tin liên hệ;
- dịch vụ không gắn POI không có toạ độ nhưng vẫn có nhãn địa điểm.

## 3. Phần B: Giao xe tận nơi (đề xuất, chờ duyệt)

### 3.1 Dữ liệu (Database-First, migration `2026xxxx_tm253_vehicle_delivery.sql`)

| Bảng | Cột mới | Ghi chú |
|---|---|---|
| `commercial.Services` | `delivery_enabled bit NOT NULL DEFAULT 0`, `delivery_fee decimal(18,2) NULL`, `delivery_radius_km int NULL`, `delivery_note nvarchar(500) NULL` | Chỉ áp dụng cho Vehicle. Có CHECK: khi `delivery_enabled = 1` thì `fee >= 0` và `radius` nằm trong [1, 50]. |
| `commercial.ServiceBookings` | `fulfilment_mode nvarchar(20) NOT NULL DEFAULT 'Pickup'` (`Pickup`/`Delivery`), `delivery_address nvarchar(400) NULL`, `delivery_latitude decimal(9,6) NULL`, `delivery_longitude decimal(9,6) NULL`, `delivery_fee decimal(18,2) NULL` (snapshot) | Có CHECK: khi `Delivery` thì phải có địa chỉ. |

Migration phải idempotent và có rollback, theo đúng mẫu migration của TM-231.

### 3.2 Quy tắc đề xuất

- **VD-01:** Chỉ dịch vụ Vehicle có `delivery_enabled` mới nhận yêu cầu `Delivery`. Các dịch vụ khác trả 400.
- **VD-02:** Khi có toạ độ, server tính khoảng cách (haversine) từ toạ độ giao tới vị trí của dịch vụ. Vượt bán kính giao thì trả lỗi riêng (MSG mới).
  - Khi không có toạ độ, nhà cung cấp tự đánh giá lúc duyệt.
  - Toạ độ được làm tròn 3 chữ số và chỉ lưu cho booking đó.
- **VD-03:** Phí giao được chốt vào booking lúc gửi yêu cầu. Tổng tiền là `unitPrice * quantity * billingUnits + deliveryFee` (theo SB-03), không theo số xe. Thay đổi phí sau này không ảnh hưởng booking cũ.
- **VD-04:** Địa chỉ giao chỉ nhà cung cấp của booking và chính traveler được xem.
- **VD-05:** Nhà cung cấp thấy hình thức nhận, địa chỉ và phí giao trước khi chấp nhận. Phiếu xác nhận hiện "Giao tới: …" thay cho "Địa điểm nhận".
- **VD-06:** Web và Mobile có thể tự điền địa chỉ chỗ ở trong lịch trình (night location), nhưng traveler phải xác nhận lại.

### 3.3 Cần chốt trước khi code

1. Phí giao tính theo lượt (đề xuất) hay theo km?
2. Có cho giao xe với `PayAtVenue` không? Đề xuất: có, phí trả tại chỗ cùng tiền thuê.
3. Có cần bổ sung UC hoặc BR mới vào Report 3 không? Đề xuất: mở rộng UC-31 và UC-79, thêm BR cho VD-01 đến VD-05.
