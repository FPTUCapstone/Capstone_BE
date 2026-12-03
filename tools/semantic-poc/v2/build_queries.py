"""Generates queries.v2.json from a compact table. AI-authored draft; labels are NOT independently validated."""
import json
from pathlib import Path

T = {'DN': '91001', 'PQ': '91002', 'SP': '91003', 'HUE': '91004', 'HN': '91005', 'HL': '91006',
     'DL': '91007', 'CT': '91008', 'NT': '91009', 'NB': '91010', 'PN': '91011', 'HCM': '91012'}

# (group, query, {tour: grade}, reason, flags)
ROWS = [
 ('g1-no-accent-typo', 'sapa', {'SP': 3}, 'Sapa là cách viết không dấu của Sa Pa trong Title/Destinations.', {}),
 ('g1-no-accent-typo', 'ha long', {'HL': 3}, 'Không dấu của Hạ Long, khớp Title và Destinations.', {}),
 ('g1-no-accent-typo', 'da lat', {'DL': 3}, 'Không dấu của Đà Lạt, khớp Title và Destinations.', {}),
 ('g1-no-accent-typo', 'phu quoc nghi duong', {'PQ': 3}, 'Không dấu, khớp điểm đến và loại hình nghỉ dưỡng.', {}),
 ('g1-no-accent-typo', 'nha trang lan bien', {'NT': 3}, 'Không dấu, khớp điểm đến và hoạt động lặn biển.', {}),
 ('g1-no-accent-typo', 'can tho cho noi', {'CT': 3}, 'Không dấu, khớp Cần Thơ và chợ nổi.', {}),
 ('g2-place-variant', 'Sài Gòn về đêm', {'HCM': 3}, 'Sài Gòn là tên gọi khác của Thành phố Hồ Chí Minh; "về đêm" khớp Title.', {}),
 ('g2-place-variant', 'TPHCM', {'HCM': 3}, 'Viết tắt của Thành phố Hồ Chí Minh.', {}),
 ('g2-place-variant', 'thành phố Hồ Chí Minh', {'HCM': 3}, 'Khớp chính xác Destinations.', {}),
 ('g2-place-variant', 'Sa Pa', {'SP': 3}, 'Khớp Destinations/Title; đối chứng cho biến thể Sapa.', {}),
 ('g2-place-variant', 'Bà Nà', {'DN': 1}, 'Bà Nà thuộc Đà Nẵng nhưng không xuất hiện trong nội dung index; chỉ mức 1. Cần người gán nhãn xác nhận.', {}),
 ('g2-place-variant', 'Đà Nẵng', {'DN': 3}, 'Khớp Destinations và Title.', {}),
 ('g2-place-variant', 'Hội An', {'DN': 3}, 'Khớp Destinations và Title.', {}),
 ('g3-destination-field', 'Lào Cai', {'SP': 3}, 'Chỉ có trong Destinations của tour Sa Pa.', {}),
 ('g3-destination-field', 'Quảng Ninh', {'HL': 3}, 'Chỉ có trong Destinations của tour Hạ Long.', {}),
 ('g3-destination-field', 'Quảng Bình', {'PN': 3}, 'Chỉ có trong Destinations của tour Phong Nha.', {}),
 ('g4-travel-style', 'nghỉ dưỡng thư giãn', {'PQ': 3, 'HL': 1}, 'Phú Quốc là nghỉ dưỡng biển; du thuyền Hạ Long liên quan một phần.', {}),
 ('g4-travel-style', 'du lịch mạo hiểm', {'PN': 3, 'SP': 2, 'NT': 1}, 'Phiêu lưu hang động khớp trọn; trekking khớp lệch; lặn biển liên quan một phần.', {}),
 ('g4-travel-style', 'tìm hiểu văn hóa lịch sử', {'HUE': 3, 'NB': 1}, 'Di sản văn hóa cố đô khớp trọn; hành hương liên quan một phần.', {}),
 ('g4-travel-style', 'tour ẩm thực địa phương', {'HN': 3}, 'Ẩm thực phố cổ Hà Nội.', {}),
 ('g4-travel-style', 'du lịch tâm linh', {'NB': 3}, 'Hành hương tâm linh Ninh Bình.', {}),
 ('g4-travel-style', 'đi chơi cùng gia đình có trẻ nhỏ', {'DL': 3}, 'Gia đình vui chơi Đà Lạt.', {}),
 ('g4-travel-style', 'nghỉ ngơi bên bãi biển', {'PQ': 3, 'NT': 1}, 'Nghỉ dưỡng biển khớp; lặn biển là hoạt động, không phải nghỉ ngơi (giữ nhãn v1).', {}),
 ('g4-travel-style', 'ngồi thuyền tham quan chợ trên sông', {'CT': 3}, 'Chợ nổi sông nước Cần Thơ. Hạ Long = 0 (vịnh, không phải sông, không có chợ).', {}),
 ('g5-long-multi-intent', 'Tôi muốn đi leo núi ngắm rừng ở miền Bắc trong vài ngày', {'SP': 3}, 'Trekking núi rừng Sa Pa.', {}),
 ('g5-long-multi-intent', 'gia đình tôi muốn nghỉ dưỡng bên biển, ở nơi yên tĩnh và ăn hải sản', {'PQ': 3, 'NT': 1}, 'Nghỉ dưỡng biển Phú Quốc khớp; Nha Trang liên quan một phần.', {}),
 ('g5-long-multi-intent', 'muốn khám phá hang động và thiên nhiên hoang sơ, thích phiêu lưu', {'PN': 3}, 'Phiêu lưu hang động Phong Nha.', {}),
 ('g5-long-multi-intent', 'chuyến đi văn hóa lịch sử đến cố đô kết hợp dạo phố cổ', {'HUE': 3, 'HN': 1}, 'Cố đô Huế khớp trọn; phố cổ Hà Nội chỉ trùng "phố cổ".', {}),
 ('g5-long-multi-intent', 'thích ăn uống đường phố và khám phá phố cổ ở thủ đô', {'HN': 3}, 'Ẩm thực phố cổ Hà Nội.', {}),
 ('g5-long-multi-intent', 'trải nghiệm sông nước miền Tây, đi chợ nổi sáng sớm', {'CT': 3}, 'Miền Tây chợ nổi Cần Thơ.', {}),
 ('g5-long-multi-intent', 'lặn ngắm san hô và cá ở vùng biển miền Trung', {'NT': 3}, 'Lặn biển ngắm san hô Nha Trang.', {}),
 ('g7-no-inference', 'tour biển nhưng không phải Phú Quốc', {'NT': 2, 'HL': 1, 'PQ': 0}, 'Người dùng loại Phú Quốc nhưng hệ thống không được suy filter loại trừ; kỳ vọng không áp filter, báo cáo vị trí của Phú Quốc.', {'expectNoFilter': True}),
 ('g7-no-inference', 'tour giá rẻ dưới 2 triệu', {}, 'Ràng buộc giá không được suy từ ngôn ngữ tự nhiên; kỳ vọng không áp filter giá. Không tính vào metric.', {'expectNoFilter': True, 'excludeFromMetrics': True}),
 ('g7-no-inference', 'đi Đà Lạt vào tháng 12', {'DL': 3}, 'Tháng 12 không được suy thành filter ngày; vẫn khớp Đà Lạt.', {'expectNoFilter': True}),
 ('g8-irrelevant', 'sửa máy tính xách tay', {}, 'Ngoài miền du lịch.', {'expectEmpty': True}),
 ('g8-irrelevant', 'visa Mỹ', {}, 'Gần miền du lịch nhưng không có tour nào liên quan.', {'expectEmpty': True}),
 ('g8-irrelevant', 'mua vé máy bay', {}, 'Gần miền du lịch nhưng không phải tìm tour.', {'expectEmpty': True}),
 ('g8-irrelevant', 'công thức nấu phở bò', {}, 'Ẩm thực nhưng không phải tour; chỉ trùng miền ẩm thực bề mặt.', {'expectEmpty': True}),
 ('g8-irrelevant', 'bảo hiểm xe máy', {}, 'Ngoài miền du lịch.', {'expectEmpty': True}),
 ('g8-irrelevant', 'đổi tiền ngoại tệ', {}, 'Gần miền du lịch nhưng không có tour liên quan.', {'expectEmpty': True}),
 ('g8-irrelevant', 'lập trình web bằng React', {}, 'Ngoài miền du lịch.', {'expectEmpty': True}),
 ('g9-operator-exact', 'Biển Xanh Travel', {'PQ': 3, 'HL': 3, 'NT': 3}, 'Tra cứu operator là khớp nhị phân.', {}),
 ('g9-operator-exact', 'Khám Phá Việt', {'SP': 3, 'DL': 3, 'PN': 3}, 'Tra cứu operator là khớp nhị phân.', {}),
 ('g9-operator-exact', 'Du lịch Miền Trung', {'DN': 3, 'HUE': 3}, 'Tra cứu operator là khớp nhị phân.', {}),
 ('g9-operator-exact', 'Sông Nước Việt', {'CT': 3, 'HCM': 3}, 'Tra cứu operator là khớp nhị phân.', {}),
 ('g9-operator-exact', 'Việt Hương', {'HN': 3, 'NB': 3}, 'Tra cứu operator là khớp nhị phân.', {}),
 ('g9-operator-exact', 'Nghỉ dưỡng biển Phú Quốc', {'PQ': 3}, 'Tra cứu tên tour chính xác.', {}),
]

out = {'version': 2, 'author': 'AI', 'independentlyValidated': False,
       'note': 'Nháp do AI soạn, chưa có hai người gán nhãn độc lập. Chỉ dùng làm điểm tham chiếu.',
       'queries': []}
for i, (group, query, rel, reason, flags) in enumerate(ROWS, 1):
    out['queries'].append({'id': f'q{i:02d}', 'group': group, 'query': query,
                           'relevance': {T[k]: v for k, v in rel.items()}, 'reason': reason,
                           'author': 'AI', **flags})
Path(__file__).with_name('queries.v2.json').write_text(
    json.dumps(out, ensure_ascii=False, indent=1) + '\n', encoding='utf-8')
print(len(ROWS))
