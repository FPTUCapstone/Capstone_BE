# POI Detail · SQL và API · 04301f8c

## Hợp đồng POI Detail · 15/12/2026

Giữ client cũ và các endpoint contact, visit-tips. Không sửa mobile. Không nhập UAT 5709–5711, không đưa vào đề xuất mới. Giữ nguyên hiển thị hiện tại cho tới khi kiểm tra liên kết và có quyết định riêng. Không tự nhập seed, phát hành hay ghi production.

| Nguồn | API v1 | Quy tắc |
|---|---|---|
| catalog.POIs.city | city string? | giữ null |
| POIs, giờ, ảnh, tag và aggregate TripMate | giữ DTO cũ | verified_at chỉ xác minh POI. Giá null chưa rõ, 0 là ước tính 0 đ. Giữ CostKind |
| PoiGuideRevisions | guide nullable, schemaVersion 1, version, publishedAtUtc | chỉ Published của Active. Dữ liệu cũ không có guide vẫn đọc được |
| payload_json | highlights, bestTimes, audiences, access, rules là string[] | thuần văn bản, mảng thiếu thành rỗng |
| payload_json | activities[{title,minutes?,notes?}], amenities[{code,state}], faq[{question,answer}] | phút nguyên dương. Tiện ích parking, shower, shade, restroom, wheelchairAccess có trạng thái yes/no/unknown |
| payload_json | prices[{label,amountMin,amountMax?,unit,currency,validUntil}] | VND, 0 ≤ min ≤ max, ghi rõ phạm vi. Không thay chi phí lịch trình |
| PoiGuideEvidence | sources[{fieldPath,url,publisher,checkedAtUtc,validUntil}], photoCredits[{photoId,alt,credit,license,url}] | HTTPS công khai, ảnh thuộc POI, đủ quyền. Loại ghi chú và danh tính nội bộ |

GET /api/v1/pois/categories trả [{id,name,poiCount}] theo Explore. GET /api/v1/pois/{id} trả 404 khi không Active. Tách Tripadvisor khỏi TripMate, giữ quyền dịch Traveler. Tour và dịch vụ chỉ lấy từ danh mục được phép xem có liên kết đúng POI, đúng phiên bản.

GET /api/v1/admin/pois/{id}/guide trả bản nháp, bản công khai và lịch sử cho Staff hoặc Administrator đang hoạt động. PUT cùng đường dẫn nhận expectedUpdatedAtUtc, expectedVersion (null khi chưa có revision), payload, evidence. POST thêm /{revisionId}/publish hoặc /{revisionId}/restore chỉ Administrator, kiểm cả hai phiên bản. Lưu nháp tạo phiên bản mới. Khôi phục sao chép bản đã xuất bản thành phiên bản mới sau khi kiểm lại nguồn. Khóa theo POI, cập nhật trạng thái và audit trong một giao dịch. 400 sai dữ liệu, 401 thiếu phiên, 403 sai quyền, 404 sai POI hoặc revision, 409 xung đột giữ dữ liệu nhập. Không cache dữ liệu quản trị.

Mỗi ý phải có nguồn được duyệt theo đường dẫn đến phần tử trong revision gốc. Hạn tính từ lúc kiểm tra, giá/giờ/liên hệ 30 ngày, tiện ích/lối vào 90 ngày, lịch sử 1 năm. Áp dụng hạn sớm hơn nếu nguồn ghi hạn hoặc sự kiện kết thúc. Ẩn ý hết hạn và liên kết mồ côi. Thiếu nguồn giữ nháp. Pilot 345 rồi 18 mẫu và fixture Thuê xe. Mỗi lô tối đa 25, đối chiếu danh tính, hash, revision trước ghi.

## Nghiệm thu

Một Published cho mỗi POI, một Draft song song, lưu Archived để đối chiếu. FK, rowversion, unique (poi_id, version_no), CHECK trạng thái và ISJSON. Index evidence theo revision và field_path, valid_until. Migration chạy lại được. Rollback giữ lịch sử. Không thay ứng viên lịch trình, ngân sách, verified_at hay tag. Số query không tăng theo số ý.

Duyệt local trong chat ngày 15/12/2026. expectedVersion là token rowversion của revision mới nhất, thay đổi cả khi duyệt. Khi lọc mảng phải đánh lại fieldPath tương ứng trong response. contentCheckedAtUtc lấy từ lần kiểm cũ nhất còn hiển thị, độc lập với publishedAtUtc.

## Google Maps · 15/12/2026

Giữ Mapbox và chỉ đường. Mở Google Maps bằng link HTTPS do người quản lý lưu, kế đến Google Place ID, CID chuẩn của nguồn Google Maps có sẵn, cuối cùng là tọa độ. CID không phải Place ID. Không trả source_url tùy ý hoặc sửa nguồn lập lịch. Admin xem link gốc hợp lệ, sửa hoặc xóa thông tin riêng trong phần liên hệ. PUT contact nhận googleMaps tùy chọn gồm url và placeId. Bỏ qua khối này giữ nguyên cấu hình cũ. Kiểm tra vai trò, phiên bản và audit như liên hệ.
