# TM-253 · Thời điểm ghi nhận kết quả dịch vụ

Phạm vi gồm UC-79/80 trong [TM-231](TM-231-spec.md), API yêu cầu đặt dịch vụ của nhà cung cấp, W103, W104 và tác vụ tự hoàn tất.

- Với đơn đã xác nhận và chưa có biên bản, lấy ngày kết thúc tại Việt Nam từ `EndAtUtc`. Nếu thiếu giờ kết thúc, dùng `StartAtUtc`. Nhà cung cấp có thể ghi hoàn tất từ 00h ngày hôm sau. Sau ba ngày trọn vẹn, hệ thống đóng thao tác thủ công và có thể tự hoàn tất một lần.
- Ví dụ trả xe ngày 21/11, thao tác mở lúc 00h ngày 22/11 và đóng lúc 00h ngày 25/11. Trong kỳ thuê, đơn vẫn giữ trạng thái xác nhận và chưa phát sinh hoa hồng.
- Đơn có biên bản hoàn tất theo các bước giao nhận thực tế. Cả thao tác hoàn tất thủ công dành cho đơn cũ và tác vụ tự hoàn tất đều bỏ qua các đơn này.
- Khách chưa nhận dịch vụ có thể bị ghi nhận vắng từ 00h sau ngày dự kiến nhận. Riêng phòng có biên bản, chờ đến giờ trả phòng 12h sau đêm đầu tiên để khách có thể đến muộn. Giữ giới hạn trạng thái của biên bản. Hoa hồng khi khách vắng bằng 0.
- Riêng nhà hàng có biên bản, thời điểm được báo vắng là giờ hẹn cộng thời gian giữ bàn đã lưu khi đặt. Dùng thao tác báo vắng của biên bản nhà hàng. Khi khách đã báo chưa được phục vụ, chờ Staff xử lý trước khi cho phép ghi vắng mặt.
- API danh sách và chi tiết trả cùng `outcomeAvailableAtUtc`, `autoCompleteAtUtc`, `noShowAvailableAtUtc`, `useStage` và `serviceCategory`. W103 và W104 kiểm tra mốc của từng thao tác. Nếu thiếu mốc hoàn tất, giao diện giữ thao tác này ở trạng thái khóa.

Xem [hướng dẫn kiểm thử trên trình duyệt](../tools/service-uat/README.md). Thay đổi này không cần migration và không sửa lại đơn đã đóng trước khi phát hành.
