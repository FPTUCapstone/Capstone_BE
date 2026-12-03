# TM-70 Semantic search — bộ nhãn query v2 (đã duyệt 2026-12-03; gán nhãn người thật hoãn)

Trạng thái: **đã duyệt 2026-12-03**. Bước 6.2–6.4 (hai người gán nhãn độc lập) **hoãn theo quyết định của developer** để có sản phẩm trước; nhãn v2 giữ trạng thái "AI soạn, chưa độc lập", công cụ gán nhãn đã sẵn sàng. Quyết định của developer 2026-12-02: (1) chưa mở rộng corpus, giữ 12 tour để kiểm tra semantic chạy đúng; (2) làm query tiếng Việt trước, query trộn ngôn ngữ để sau; (3) query operator tính vào bộ semantic; (4) người gán nhãn độc lập chưa xác định. Không sửa `tools/semantic-poc/queries.json` và `tours.json` cho tới khi được duyệt, vì test C#/Python và `demo.py` đang phụ thuộc vào chúng. Bộ v2 là file riêng.

Nguồn: kết quả thẩm định ngày 2026-12-02 trên `develop@3fc2f8d3`, model E5 pinned `fd1525a9…`, brute-force cosine trên 12 tour × 12 query. Bộ nhãn v1 do AI tạo, chưa có người thật thẩm định.

## 1. Mục tiêu

Có bộ nhãn đủ tin cậy để (a) so lexical / semantic / hybrid, (b) cân nhắc threshold và trọng số RRF, (c) phát hiện hồi quy khi đổi model hoặc nội dung index. Không dùng nhãn v1 để kết luận về chất lượng production.

## 2. Thang điểm (áp dụng cho mọi nhãn)

Đánh giá chỉ dựa trên **nội dung được index**: Title, Destinations, Operator (đúng phạm vi spec E2E). Không dựa trên kiến thức ngoài mà người dùng không thấy.

| Điểm | Định nghĩa |
| --- | --- |
| 3 | Đáp ứng trọn ý định chính của query (điểm đến + loại trải nghiệm đều khớp). |
| 2 | Khớp ý định chính nhưng thiếu hoặc lệch một thành phần phụ. |
| 1 | Liên quan một phần, người dùng vẫn có thể thấy hữu ích. |
| 0 | Không liên quan, hoặc chỉ trùng từ khóa bề mặt nhưng sai ý. |

Query tra cứu tên operator hoặc tên chính xác là khớp nhị phân: dùng 3, không dùng 2.

## 3. Sửa nhãn v1

| Query | Hiện tại | Đề xuất | Lý do |
| --- | --- | --- | --- |
| ngồi thuyền tham quan chợ trên sông | 91006 Hạ Long = 1 | 0 | Vịnh không phải sông, không có chợ. Chỉ trùng từ "thuyền". |
| khám phá Việt Nam | 5 tour mức 1 tùy ý | Bỏ khỏi bộ chấm điểm hoặc gán 1 cho cả 12 tour | Không phân biệt được tour. Model xếp Đà Lạt (không nhãn) trên Phong Nha và Huế (có nhãn). |
| Biển Xanh Travel | 2 cho 3 tour | 3 cho 3 tour | Tra cứu operator là khớp nhị phân. |
| nghỉ ngơi bên bãi biển | 91009 = 1 | Giữ, ghi chú | Lặn biển là hoạt động, không phải nghỉ ngơi. Chênh 0,0013 với 91002 là nhiễu, không phải lỗi nhãn. |

## 4. Phạm vi cần bổ sung

Quan sát từ v1: Ninh Bình (91010) và TP.HCM (91012) không có trong bất kỳ query nào; 8/12 query chỉ có một tour liên quan; nhiều query gần như chép lại title.

Nhóm query cần thêm, mỗi nhóm tối thiểu 3 query:

1. Không dấu và gõ sai chính tả ("sapa", "ha long", "da lat").
2. Biến thể tên địa danh: Sapa/Sa Pa, Sài Gòn/TPHCM/Thành phố Hồ Chí Minh, Bà Nà.
3. Điểm đến chỉ nằm trong trường Destinations (Lào Cai, Quảng Ninh, Quảng Bình).
4. Ý định theo phong cách du lịch: nghỉ dưỡng, mạo hiểm, văn hóa, ẩm thực, tâm linh, gia đình.
5. Query dài, nhiều ý.
6. Query tiếng Anh hoặc trộn Anh–Việt ("beach resort Phu Quoc", "food tour Hà Nội"). **Hoãn**: đợt đầu chỉ tiếng Việt.
7. Query có phủ định hoặc ràng buộc không được suy luận (spec cấm suy filter từ ngôn ngữ tự nhiên): ghi rõ kỳ vọng là **không** áp filter.
8. Query không liên quan (kỳ vọng rỗng): tối thiểu 5, gồm cả query gần miền du lịch nhưng ngoài phạm vi (ví dụ "visa Mỹ", "mua vé máy bay").
9. Tra cứu operator và tên chính xác (đo lexical làm đối chứng).

Ràng buộc phủ: mỗi tour trong corpus phải là đáp án (nhãn ≥ 2) của ít nhất 2 query.

## 5. Corpus

- Giai đoạn A (kiểm tra nhanh): giữ 12 tour tổng hợp để so sánh với v1.
- Giai đoạn B (**hoãn**, chưa được duyệt): mở rộng lên khoảng 60 tour tổng hợp, có tour trùng điểm đến khác loại hình, tour khác điểm đến cùng loại hình, và tên operator trùng.
- Bộ 120 Tour chính thức của SEM-D1–D5 **chưa được duyệt**, nằm ngoài phạm vi spec này. Không coi kết quả giai đoạn B là kết quả đánh giá chính thức.
- ID tổng hợp dùng dải riêng, không đụng 91001–91012.

## 6. Quy trình gán nhãn

1. AI soạn nháp bộ v2 (query + nhãn đề xuất + lý do), ghi rõ người soạn là AI.
2. Hai người thật gán nhãn **độc lập**, không xem nhãn nháp, không xem kết quả model.
3. Tính độ đồng thuận giữa hai người gán (Cohen's kappa có trọng số) trên toàn bộ cặp query–tour. Ngưỡng chấp nhận do BA/Owner chốt.
4. Các cặp bất đồng được thảo luận, ghi lý do. Nhãn cuối cùng và lý do lưu cùng file.
5. Nhãn của AI chỉ dùng làm điểm tham chiếu, không dùng làm sự thật chuẩn.

## 7. Đo lường

- Metric: nDCG@5, recall@5, precision@5, MRR; báo cáo riêng theo nhóm query và theo mode (lexical / semantic / hybrid).
- Query kỳ vọng rỗng: báo cáo tỷ lệ query vẫn trả kết quả và phân bố điểm cao nhất; không tính vào nDCG/recall.
- Với mỗi mode, báo khoảng tin cậy (bootstrap theo query). Không kết luận khi khoảng chồng nhau.
- Phân bố điểm cosine của cặp có nhãn ≥ 2 và nhãn 0, để làm dữ kiện cho quyết định threshold. Không chọn threshold trong spec này.

## 8. Tiêu chí nghiệm thu

1. File nhãn v2 có định dạng và lược đồ được kiểm tra bằng test (ID tồn tại, điểm ∈ 0..3, mỗi query có lý do khi nhãn ≥ 1).
2. Test phủ: mọi tour là đáp án của ít nhất 2 query; mỗi nhóm ở mục 4 đủ số query tối thiểu.
3. Có báo cáo so sánh ba mode trên v2, kèm giới hạn: nhãn chưa độc lập cho tới khi bước 6.2–6.4 hoàn tất.
4. v1 và test hiện có giữ nguyên và vẫn pass.

## 9. Ngoài phạm vi

Chọn threshold, chọn trọng số RRF, thay model, thay nội dung index, đánh giá trên dữ liệu production, và bộ 120 Tour chính thức.

## 10. Câu hỏi cần xác nhận

1. Ai là hai người gán nhãn độc lập, và ngưỡng kappa chấp nhận được?
2. Có cho phép mở rộng corpus tổng hợp lên khoảng 60 tour ở giai đoạn B không?
3. Query tiếng Anh và trộn ngôn ngữ có nằm trong phạm vi sản phẩm của TM-70 không (cần BA xác nhận theo Report 3)?
4. ~~Query operator~~ Đã quyết định: tính vào bộ semantic.
5. Còn mở: ai là hai người gán nhãn độc lập (câu 1).
