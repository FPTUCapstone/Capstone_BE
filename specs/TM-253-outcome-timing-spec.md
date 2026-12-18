# TM-253 · Đồng bộ thời điểm ghi nhận kết quả dịch vụ

Phần bổ sung cho mục 4 của service-lifecycle-hardening-spec.md, UC-79/80. Giữ nguyên điều kiện nghiệp vụ trong ServiceBooking và ServiceRequestLifecycleProcessor.

- Với đơn không có biên bản, ghi hoàn tất từ 00h ngày sau ngày kết thúc tại Việt Nam. Chỉ khi thiếu giờ kết thúc mới dùng ngày bắt đầu. Hết ba ngày trọn vẹn thì dừng ghi tay và cho tác vụ nền tự hoàn tất. Không tính hoa hồng trong lúc dịch vụ chưa kết thúc.
- Đơn có biên bản không tự hoàn tất. Trả sớm vẫn phải đóng biên bản qua các bước đã có. Vắng mặt là hành động riêng, chỉ áp dụng khi khách chưa nhận dịch vụ theo quy tắc hiện có. Nhà hàng có biên bản dùng luồng riêng.
- GET /api/v1/provider/service-booking-requests và GET /api/v1/provider/service-booking-requests/{id} cung cấp mốc hoàn tất, tự hoàn tất và báo vắng mặt riêng. Danh sách có thêm loại dịch vụ và trạng thái biên bản. Không thay đổi dữ liệu lưu, lệnh POST hoặc mã lỗi. Các trường thêm vào phản hồi cũ phải tương thích.
- W103 không đánh dấu sẵn sàng hoàn tất dựa trên ngày nhận. W104 không hiển thị nút hoàn tất khi chỉ được báo vắng. Không mở sớm nếu thiếu mốc từ máy chủ. Không thay đổi quy tắc hủy, tính tiền, giữ xe, gợi ý giờ, thời gian giữ bàn hay PR #360.
