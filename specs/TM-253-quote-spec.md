# TM-253 · Xác nhận đơn giá khi chuyển dịch vụ

Khi đổi sang dịch vụ khác, khách và đối tác gửi lại đơn giá và đơn vị tính hiển thị lúc chọn. GET `/api/v1/{role}/service-ops/{id}/changes` đã trả hai giá trị này trong từng lựa chọn. POST cùng đường dẫn nhận thêm `expectedPriceAmount` (decimal) và `expectedPriceUnit` (chuỗi). Hai trường này độc lập với `amount`, giá riêng mà chỉ đối tác có thể đề xuất.

Nếu thiếu một trường hoặc giá niêm yết hay đơn vị đã thay đổi, trả 409 trước khi tạo đề xuất. Giữ nguyên đơn, tiền, lịch và quyền phản hồi. Tải lại để người dùng tự quyết định có gửi lại hay không. Việc đổi giờ, đổi số khách và gia hạn cùng dịch vụ vẫn dùng giá đã đặt. Giữ nguyên kiểm tra phiên bản, điều khoản, quyền và sức chứa.

Triển khai hai ứng dụng có gửi giá trước khi bật kiểm tra bắt buộc trên máy chủ. Phiên bản cũ vẫn thao tác được trên cùng dịch vụ nhưng sẽ phải cập nhật để đổi sang dịch vụ khác.
