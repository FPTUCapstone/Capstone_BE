# TM-253 · Chống đặt trùng xe

Đã duyệt ngày 18/12/2026. Đối chiếu backend develop 5c6c7d42 và review dịch vụ ngày 17/12. Đây là bản sửa riêng cho kiểm tra sức chứa kế thừa TM-77 và TM-231.

## Phạm vi

- Xe của cùng ServiceId dùng chung số lượng. Giữ lịch công bố theo giờ nhận và mỗi 24 giờ với xe thuê theo ngày. Mỗi mốc bắt buộc phải có slot. Trong từng đoạn đến mốc kế tiếp hoặc giờ trả, tổng xe đang giữ cộng xe yêu cầu không được vượt số lượng slot của đoạn. Tôn trọng cả giới hạn của slot đã dùng bởi đơn đang giữ khi hai slot có số lượng khác nhau.
- Tính theo [nhận, trả), trả đúng lúc khách sau nhận thì không trùng. Không tự cộng thời gian chuẩn bị. Đơn thiếu giờ trả giữ quy tắc tại đúng mốc nhận, không tự gán 24 giờ.
- Chỉ Confirmed và AwaitingPayment giữ xe. Không giữ khi mới gửi. Khi đơn hết hạn đã chuyển PaymentExpired, giải phóng xe. Khi phục hồi giao dịch thanh toán đúng hạn phải kiểm tra lại.
- POST /api/v1/traveler/service-booking-requests và POST /api/v1/provider/service-booking-requests/{id}/decision giữ DTO và lỗi thiếu xe MSG71 hiện hành. Không đổi schema, giá, giao xe, khách sạn, nhà hàng hay quy tắc hoàn tất.

## Nghiệm thu

Một xe, hai yêu cầu 08–16h và 14–18h. Duyệt trước đơn nào cũng chỉ được giữ một, kể cả duyệt đồng thời. Với hai xe, hai đơn một xe 08–12h và 12–16h vẫn cho phép thêm một xe 08–16h. Thử cả thiếu giờ trả, lượng xe khác nhau, qua đêm, nhiều ngày, hết hạn và phục hồi thanh toán. Dịch vụ khác không ảnh hưởng.

## Đối chiếu với quy trình cho thuê thực tế

[Booqable phân biệt lưu yêu cầu với giữ hàng](https://help.booqable.com/en/articles/1253980-how-to-save-or-reserve-orders). TripMate tiếp nhận nhiều yêu cầu chờ duyệt cùng lúc. Đối tác duyệt đến đâu, hệ thống kiểm tra lại và giữ xe đến đó. Đơn chờ thanh toán đã được duyệt nên vẫn chiếm xe. Khi tiền đến đúng hạn nhưng thông báo đến sau lúc giải phóng xe, chỉ phục hồi nếu còn đủ xe trong toàn khoảng thuê. Nếu hết xe, chuyển sang chờ hoàn tiền theo quy trình hiện có.

[Booqable mô tả quản lý số lượng và từng tài sản](https://help.booqable.com/en/articles/3461344-glossary-of-booqable-terms). TripMate có số lượng theo dịch vụ và giờ nhận. Không có mã từng xe để đối chiếu giữa hai dịch vụ. Vì vậy giới hạn bảo đảm là trong một dịch vụ. Ví dụ có hai xe, khách A thuê 08–12h, B thuê 12–16h thì C có thể thuê 08–16h. Đếm tất cả đơn giao nhau với C sẽ từ chối nhầm.

[Odoo cho phép đặt thời gian chuẩn bị giữa hai lượt](https://www.odoo.com/documentation/18.0/applications/sales/rental.html). Mặc định của bản sửa này là 0 phút theo quyết định đã duyệt. Điều đó chỉ phù hợp khi đối tác có thể bàn giao ngay. Nếu cần kiểm xe, tiếp nhiên liệu hoặc giao xe tận nơi, nên cấu hình thời gian chuẩn bị theo dịch vụ và hiển thị trước khi khách gửi yêu cầu. Không tự tăng tiền thuê theo thời gian chuẩn bị.

## Giới hạn và trường hợp cần theo dõi

- Lịch còn xe tại giờ nhận chưa đảm bảo còn xe tới giờ trả. Khi khách đã chọn cả hai giờ, nên hiển thị số xe khả dụng cho toàn kỳ ở giao diện. Bản sửa này kiểm tra ở backend.
- Khi giảm số lượng, kiểm tra cả các lượt nhận muộn hơn trong đoạn thuê đã được duyệt của khung giờ đó. Đơn xe cũ thiếu mã gửi vẫn phải kiểm tra khi duyệt.
- Đơn không có giờ trả chỉ giữ tại giờ nhận theo quyết định tương thích. Nếu khách thực tế vẫn sử dụng xe thì lịch có thể sai. Đề xuất bắt buộc chọn giờ trả cho đơn mới ở cả Web và Mobile trong thay đổi hợp đồng tiếp theo.
- Khách trả trễ, xe hỏng, một xe đăng trong nhiều dịch vụ hoặc hai đơn đã trùng từ trước cần đối tác xử lý. Bản sửa không tự hủy hoặc đổi các đơn đã xác nhận.
