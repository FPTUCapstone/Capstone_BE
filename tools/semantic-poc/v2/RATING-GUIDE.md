# Hướng dẫn gán nhãn độc lập (TM70 v2)

Dành cho hai người gán nhãn. Làm **độc lập**, không trao đổi, không xem file nhãn AI (`queries.v2.json`), báo cáo, hay kết quả tìm kiếm của hệ thống.

1. Tạo bảng trắng: `python rating.py sheet rater-<tên>.csv` (hoặc nhận file có sẵn từ người điều phối). Mở bằng Excel/Google Sheets, giữ UTF-8.
2. Với mỗi dòng (một query với một tour), điền cột `grade` ∈ 0..3. Cột `note` tùy chọn.
3. Chỉ dựa trên **nội dung hiển thị**: Title, Destinations, Operator. Không dùng kiến thức ngoài mà người dùng không thấy.

| Điểm | Định nghĩa |
| --- | --- |
| 3 | Đáp ứng trọn ý định chính của query (điểm đến và loại trải nghiệm đều khớp). |
| 2 | Khớp ý định chính nhưng thiếu hoặc lệch một thành phần phụ. |
| 1 | Liên quan một phần, người dùng vẫn có thể thấy hữu ích. |
| 0 | Không liên quan, hoặc chỉ trùng từ khóa bề mặt nhưng sai ý. |

- Query tra cứu tên operator hoặc tên chính xác: chỉ dùng 3 (đúng) hoặc 0 (sai).
- Query ngoài miền du lịch: thường tất cả là 0.
- Nhớ điền **mọi** dòng; script từ chối file thiếu điểm.
- Không commit file đã điền vào repo cho tới khi cả hai xong.

Sau khi cả hai nộp: `python rating.py kappa rater-a.csv rater-b.csv disagreements.csv`. Script in độ đồng thuận và weighted kappa (đề xuất ngưỡng ≥ 0,6, BA/Owner chốt), rồi tạo bảng các cặp bất đồng để thảo luận và điền `final_grade`, `final_reason`.
