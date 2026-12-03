# TM70 — Báo cáo so sánh lexical / semantic / hybrid trên bộ nhãn v2

Ngày chạy: 2026-12-03. Branch `tm70-semantic-label-v2` (từ `develop@3fc2f8d3`). Model `intfloat/multilingual-e5-small@fd1525a9…`, 384 chiều.

## Giới hạn (đọc trước)

- **Nhãn do AI soạn, chưa có hai người gán nhãn độc lập** (spec mục 6.2–6.4 chưa làm). Số liệu chỉ là điểm tham chiếu, không phải kết luận chất lượng production.
- Corpus tổng hợp 12 tour, 47 query tiếng Việt (39 query có điểm số). Query tiếng Anh và trộn ngôn ngữ hoãn.
- Đo trực tiếp model + Qdrant trên collection tạm `tm70_poc_*` (đã xóa sau khi chạy), **không** qua endpoint dev `/api/dev/tours/search` và không qua SQL. Hybrid là RRF (k=60) tự tính trên toàn bộ xếp hạng semantic và lexical, cùng công thức với `DevTourSearch`. Lexical là bộ so sánh "khớp mọi token" của `demo.py`, không phải SQL thật.
- Với 39 query, khoảng tin cậy rộng. Chỉ coi là khác biệt khi khoảng không chồng nhau.

## Kết quả tổng (nDCG@5, trung bình, khoảng tin cậy 95% bootstrap theo query)

| Mode | nDCG@5 | recall@5 | MRR |
| --- | --- | --- | --- |
| lexical | 0,46 [0,31–0,62] | 0,46 | 0,46 |
| semantic | 0,92 [0,86–0,97] | 0,97 | 0,88 |
| hybrid | 0,95 [0,90–0,99] | 0,97 | 0,92 |

Semantic và hybrid cao hơn lexical rõ rệt. Semantic và hybrid **không** phân biệt được với nhau (khoảng chồng).

## Theo nhóm (nDCG@5)

| Nhóm | n | lexical | semantic | hybrid |
| --- | --- | --- | --- | --- |
| Không dấu / gõ sai | 6 | 0,83 | 0,88 | 1,00 |
| Biến thể địa danh | 7 | 0,57 | 1,00 | 1,00 |
| Điểm đến chỉ trong Destinations | 3 | 1,00 | 0,88 | 1,00 |
| Phong cách du lịch | 8 | 0,00 | 0,85 | 0,85 |
| Query dài nhiều ý | 7 | 0,00 | 0,96 | 0,96 |
| Không suy filter | 2 | 0,00 | 0,79 | 0,79 |
| Tra cứu operator / tên | 6 | 1,00 | 1,00 | 1,00 |
| Không liên quan | 7 | không tính | không tính | không tính |

Mỗi nhóm chỉ có 2–8 query nên con số theo nhóm chỉ mang tính gợi ý.

## Các điểm đáng chú ý

1. **Semantic yếu ở tên địa danh không dấu khi gặp tour khác cùng từ**: "ha long", "can tho cho noi", "Quảng Bình" đưa tour Hà Nội/Ninh Bình lên trước đáp án (nDCG semantic 0,63). Lexical và hybrid xử lý đúng. Đây là lý do nên giữ hybrid.
2. **Query "du lịch mạo hiểm"** (nDCG semantic 0,20): đáp án Phong Nha không vào top 5. Một phần có thể do nhãn; cần người gán nhãn xác nhận.
3. **Query không liên quan: semantic luôn trả đủ 12 tour (100%)**, lexical trả 0. PoC chưa có ngưỡng điểm. Cosine top của 7 query ngoài miền du lịch nằm trong 0,79–0,83.
4. **Phân bố cosine chồng lấn mạnh**: cặp nhãn ≥ 2 trải từ 0,802 đến 0,886 (trung vị 0,840); cặp nhãn 0 trải từ 0,752 đến 0,868 (trung vị 0,804). Không có ngưỡng đơn giản tách sạch hai nhóm, và cosine của query không liên quan nằm trong vùng của đáp án. Spec không chọn ngưỡng; đây chỉ là dữ kiện cho quyết định sau.
5. **Không suy filter**: "tour biển nhưng không phải Phú Quốc" vẫn xếp Phú Quốc hạng 1 (không có suy luận loại trừ, đúng kỳ vọng spec). "tour giá rẻ dưới 2 triệu" và "đi Đà Lạt vào tháng 12" không bị lọc theo giá/ngày; Đà Lạt vẫn đứng đầu.

## Việc đã làm

- `tools/semantic-poc/v2/queries.v2.json` (sinh bởi `build_queries.py`), `evaluate_v2.py`.
- `services/embedding-service/test_labels_v2.py`: 9 test lược đồ, phủ và bất biến v1 (ID tồn tại, điểm 0..3, có lý do, operator nhị phân, tối thiểu theo nhóm, mỗi tour là đáp án ≥ 2 query, hash v1 không đổi).
- Kết quả: 15/15 test Python pass (test_protocol, test_comparator, test_request, test_labels_v2). v1 không bị sửa.

## Chưa làm / còn thiếu

- Hai người gán nhãn độc lập, kappa có trọng số, nhãn cuối (spec 6.2–6.4). **Chặn việc coi nhãn v2 là chuẩn.**
- Chưa chạy lại qua endpoint dev + SQL; chưa chạy lại test .NET (không có thay đổi C#).
- Giai đoạn B (60 tour), query Anh/trộn ngôn ngữ, chọn ngưỡng và trọng số RRF: ngoài phạm vi.
- Lỗi nền "Administrative notification delivery batch failed" ở backend chưa điều tra.

## Tái lập

```
.venv-semantic/Scripts/python.exe tools/semantic-poc/v2/build_queries.py
cd services/embedding-service && ../../.venv-semantic/Scripts/python.exe -m unittest test_labels_v2
.venv-semantic/Scripts/python.exe tools/semantic-poc/v2/evaluate_v2.py --output <đường dẫn ngoài repo>
```
Cần embedding service `:8017` và Qdrant `:6337` đang chạy.
