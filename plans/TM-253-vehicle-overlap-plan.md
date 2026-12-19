# TM-253 · Kế hoạch kiểm thử và sửa backend

Đã duyệt cùng spec ngày 18/12/2026. Dùng nhánh fix/tm253-vehicle-overlap tách từ develop. Chạy các ca kiểm thử liên quan trên nền sạch trước khi sửa.

1. Viết test thất bại trong CommercialServiceBookingHandlerTests.Tm253VehicleOverlap.cs, ProviderRequestAcceptTests.cs và ServicePaymentCompletionTests.cs. Tái hiện đơn muộn được giữ trước, kiểm tra cả hai thứ tự, đơn liền nhau, số lượng, nhiều ngày và thanh toán đến trễ.
2. Thêm VehicleAvailability.cs cạnh CommercialServiceBookingHandler.cs. Đọc các khoảng giao nhau theo ServiceId, xét cực đại đồng thời tại mốc thay đổi, tránh cộng các đơn không giao nhau. Giữ kiểm tra slot bắt buộc và cách tính tiền hiện có. Dùng chung tại gửi, ProviderRequestMutationService.cs khi duyệt và ServicePaymentCompletion.cs khi phục hồi.
3. Đồng bộ các giao dịch thay đổi số xe theo dịch vụ trước khi đọc lại sức chứa. Rà thứ tự khóa trong SqlServerServiceProviderRequestLock.cs và thao tác công bố slot. Kiểm tra hai giờ nhận khác nhau cùng tranh xe cuối bằng Tm231AcceptSqlServerTests.cs với SQL Server thử nghiệm riêng.
4. Chạy dotnet test TripMate.slnx --filter "FullyQualifiedName~CommercialServiceBookingHandlerTests|FullyQualifiedName~ProviderRequestAcceptTests|FullyQualifiedName~ServicePaymentCompletionTests|FullyQualifiedName~Tm231AcceptSqlServerTests", sau đó dotnet build TripMate.slnx. Xác nhận riêng test SQL chạy thật, ghi rõ mọi ca bị bỏ qua. Kiểm tra diff và mở PR vào develop để chạy bộ kiểm thử SQL Server, Redis và các nhóm còn lại trên CI.
