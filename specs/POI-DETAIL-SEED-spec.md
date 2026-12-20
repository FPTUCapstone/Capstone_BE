# Spec: Seed nội dung có nguồn cho trang chi tiết POI (POI-DETAIL-SEED) — v1.1, ĐÃ DUYỆT 19/12/2026

Repo: Capstone_BE, base `develop` @ 9c634a49. Branch: `feat/poi-detail-realistic-seed`. Không đụng Web/Mobile, không đổi schema.
Chưa có mã Jira; đề xuất tạo ticket trước khi mở PR.

## 1. Hiện trạng (đọc API công khai production ngày 19/12/2026)
- 2.889 POI Active. `visitTips`, `phoneNumber`, `websiteUrl` trống ở mọi POI; không POI nào có guide đã xuất bản
  (`catalog.PoiGuideRevisions`, migration `20261215_poi_guide.sql` đã chạy).
- 25 POI nổi bật (ID production 1–13 và 336–366) có mô tả tốt, nhưng một số giá trị lệch nguồn chính thức:
  Bảo tàng Đà Nẵng ghi nghỉ CN/T2 (trang bảo tàng: mở hằng ngày); Bảo tàng Chăm 07:30 (trang bảo tàng: 07:00);
  Mỹ Sơn 06:30–17:30 (BQL: 06:00–17:00); Rừng dừa Bảy Mẫu giá vé 150.000 (vé vào 30.000, thúng tính riêng);
  Cù Lao Chàm giá 0 (phí tham quan 70.000 + môi trường 20.000); Trà Quế "hơn 300 năm" (Trung tâm Bảo tồn Hội An: thế kỷ XVI);
  Tấn Ký ghi "đầu tiên được công nhận di tích" (nguồn lệch năm 1985/1990).
  Cập nhật 20/12/2026: production đã sửa giá Cù Lao Chàm thành 100.000 (19/12 08:17 UTC); chủ đồ án quyết giữ giá
  đó, seed không sửa giá Cù Lao Chàm nữa.
- TM-251 (chưa merge) giữ 8 POI khác theo `updated_at` snapshot 06/12; seed này không được chạm 8 POI đó.

## 2. Phạm vi (đã chọn với chủ đồ án ngày 19/12/2026)
IN
1. **25 POI tuyển chọn**: mẹo tham quan, liên hệ chính thức (khi có), sửa giờ/giá/mô tả lệch nguồn, và một guide
   đã xuất bản với nguồn cho từng mục. Dữ liệu ở `database/poi-enrichment/poi-detail-seed/curated.json`,
   ghi chép tra cứu ở `README.md` cùng thư mục.
2. **Mẹo chung theo loại** cho các POI Active còn lại có `visit_tips IS NULL`, thuộc 13 loại: Bảo tàng, Điểm tham quan
   thiên nhiên, Công viên chủ đề, Công viên nước, Danh lam & Di sản, Lưu trú, Giải trí, Thiên nhiên, Văn hóa, Ẩm thực,
   Bãi biển, Kiến trúc, Lịch sử, Mua sắm, Thư giãn. Mỗi câu phải đúng với mọi POI cùng loại, không có số liệu riêng.
   Bỏ qua Giao thông, Giáo dục, Thể thao, Thuê xe (quá khác nhau) và POI có "UAT" trong tên.
3. Migration SQL idempotent + rollback, sinh bằng script từ dữ liệu (không sửa tay).

OUT: số điện thoại/website không có nguồn chính thức; đánh giá, điểm sao, ảnh; POI ngoài danh sách; chạy lên Azure
(chỉ sau khi người duyệt azure-db đồng ý, qua workflow `DB migrate (Azure SQL)`).

## 3. Quy tắc dữ liệu
- Chỉ dùng chi tiết đọc trực tiếp trên trang nguồn ngày 19/12/2026. Nguồn ưu tiên: trang chính thức của đơn vị quản lý,
  cổng du lịch Đà Nẵng (danangfantasticity.com, Sở Du lịch), báo Tuổi Trẻ/VnExpress. Hai nguồn mâu thuẫn → bỏ chi tiết
  hoặc lấy nguồn của đơn vị quản lý; ghi lại trong README.
- Guide: payload đúng `PoiGuidePayload` (camelCase, schemaVersion 1), mỗi mục có một evidence `Approved` trỏ tới nguồn.
  `checked_at = 2026-12-19T00:00:00Z`, `valid_until = checked_at + 365 ngày`. Theo `PoiGuideValidator`, giá và thời điểm
  tự ẩn sau 30 ngày (18/01/2027), tiện ích/cách đến sau 90 ngày, còn lại sau 365 ngày. Muốn giữ giá phải kiểm lại nguồn
  và xuất bản lại qua màn hình quản trị guide.
- `visit_tips` ≤ 1.000 ký tự, không ký tự điều khiển ngoài `\n`; điện thoại qua được `PointOfInterest.NormalizePhoneNumber`;
  website HTTPS.

## 4. Hành vi migration `20261219_poi_detail_curated_seed.sql`
- Khớp POI theo `name` (Latin1_General_100_CI_AI) + `latitude` + `longitude`, không theo `poi_id`. Một key khớp > 1 POI → THROW,
  không đổi gì. POI không khớp → bỏ qua và PRINT (DB test/dev không có dữ liệu → không làm gì).
- Mô tả, giá, thời lượng, giờ mở cửa: chỉ ghi khi POI Active, `updated_at` = snapshot và giá trị hiện tại = giá trị cũ.
- `visit_tips`, `phone_number`, `website_url`: chỉ ghi khi đang NULL.
- Guide: chỉ chèn khi POI chưa có revision nào; editor = reviewer = Administrator Active có `user_id` nhỏ nhất; không có
  Administrator → bỏ qua guide và PRINT. Revision `Published`, `version_no = 1`, `created_at = published_at = SYSUTCDATETIME()`.
- Mẹo theo loại: `visit_tips IS NULL`, `status = 'Active'`, đúng `category_id`, tên không chứa "UAT", không thuộc 25 POI
  tuyển chọn và 8 POI TM-251 (khớp tên + tọa độ).
- POI có thay đổi → `updated_at = SYSUTCDATETIME()`. Khóa `TripMate:PoiMutation:{id}` như TM-251 cho 25 POI tuyển chọn.
- Chạy lại lần hai không đổi gì.
- Ghi một dòng `AuditLog` cho mỗi guide được chèn, cùng định dạng `AuditLog.CreatePoiUpdated` của màn quản trị guide, actor = Administrator làm reviewer (đã duyệt 19/12). Thay đổi master/mẹo không ghi audit (giống TM-251).

## 5. Rollback `rollback/20261219_poi_detail_curated_seed.sql`
- Trả mô tả/giá/thời lượng/giờ về giá trị cũ nếu hiện tại vẫn bằng giá trị seed.
- Xóa `visit_tips`/điện thoại/website nếu vẫn bằng giá trị seed (kể cả mẹo theo loại).
- Xóa guide seed (evidence trước, revision sau) chỉ khi POI chỉ có đúng revision đó và payload vẫn trùng payload seed.

## 6. Tiêu chí nghiệm thu
1. Mỗi mục guide của 25 POI qua `PoiGuideValidator.ToPublic` tại thời điểm 2026-12-19 mà không bị lọc (unit test C#).
2. Script sinh migration có test: mọi mục có nguồn, URL nguồn HTTPS không query, mẹo ≤ 1.000 ký tự, điện thoại hợp lệ.
3. SQL Server: DB trống → không đổi; fixture với ID lệch production → áp đúng; chạy hai lần → không đổi lần hai;
   POI bị sửa sau snapshot → giữ nguyên giá trị người sửa; rollback trả về như cũ; trùng khớp nhiều POI → THROW.
4. `dotnet build` + test như CI (`Category!=SqlServer&Category!=Redis`) xanh; nhóm `Category=SqlServer` liên quan xanh.

## 7. Rủi ro
- Giá vé đổi sau ngày kiểm: guide tự ẩn giá sau 30 ngày; giá master (`estimated_visit_cost`) vẫn hiển thị.
- Chùa Cầu, Phúc Kiến, Tấn Ký giữ `estimated_visit_cost = 0` để lịch trình không cộng trùng vé phố cổ; web hiện
  "Miễn phí" ở thẻ giá; guide và mẹo ghi rõ cần vé phố cổ (đã duyệt giữ 0 ngày 19/12).
