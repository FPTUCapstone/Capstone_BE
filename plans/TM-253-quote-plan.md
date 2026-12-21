# TM-253 · Kiểm tra giá khi đổi dịch vụ

1. Chạy bộ kiểm thử nền. Trong `tests/TripMate.Application.UnitTests/Features/CommercialServices/Booking/ServiceCapacityAndChangesTests.cs`, tái hiện giá thiếu, tăng, giảm, đổi đơn vị và thử lại sau khi đọc giá mới.
2. Bổ sung hai trường tùy chọn cho DTO trong `src/TripMate.Application/Features/ServiceProviderRequests/ServiceChanges.cs`. Với dịch vụ khác, so sánh cả hai với lựa chọn hợp lệ trước khi lập đề xuất.
3. Chạy `dotnet test tests/TripMate.Application.UnitTests --filter FullyQualifiedName~ServiceCapacityAndChangesTests`. Kiểm tra 409 giữ nguyên đơn và hai vai trò có thể gửi đúng giá. Kiểm thử hồi quy cùng dịch vụ và payload của Web, Mobile.
