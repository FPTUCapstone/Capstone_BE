# TM-253 · Kiểm tra và đồng bộ mốc kết quả

1. Trên hai worktree feat/service-lifecycle-hardening, kiểm tra trạng thái và chạy bộ test liên quan trước khi sửa. Giữ toàn bộ thay đổi có sẵn, không đưa chúng vào PR khác.
2. Backend — thêm ca phòng sáu đêm, xe qua nửa đêm và biên tự hoàn tất vào ServiceBookingLifecycleTests.cs. Kiểm tra ánh xạ danh sách và chi tiết qua ProviderRequestHandlerTests.cs, sau đó bổ sung trường trong ProviderRequestContracts.cs. Chạy các test ServiceProviderRequests, gồm các test hiện có về đơn xe bảy ngày, biên bản và vắng mặt.
3. Web — thêm test cho danh sách và chi tiết W103/W104, ánh xạ trong providerBookingService.ts và types/index.ts. Dùng một hàm chung để kiểm tra thời hạn, đồng bộ KPI, lời nhắc và thao tác trong ServiceBookingRequestsView.tsx và BookingDecisionOutcomeView.tsx. Chạy Vitest nhóm nhà cung cấp, lint và kiểm tra kiểu.
4. Đối chiếu diff với trạng thái đầu phiên, ghi kết quả, phần chưa kiểm thử và phụ thuộc vào nhánh hiện tại. Không tự commit hoặc triển khai cả nhánh đang dở.
