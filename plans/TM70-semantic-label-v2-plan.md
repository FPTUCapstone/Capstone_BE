# TM70 — Kế hoạch bộ nhãn semantic v2 (đã duyệt 2026-12-03; gán nhãn người thật hoãn)

Spec: `specs/TM70-semantic-label-v2-spec.md` (developer đã duyệt 2026-12-03).
Branch: `tm70-semantic-label-v2` (từ `develop@3fc2f8d3`).
Ràng buộc: không sửa `tools/semantic-poc/queries.json`, `tours.json`, `demo.py`; không đổi schema, route, model hay nội dung index. Bộ v2 là file riêng. Chỉ query tiếng Việt, corpus giữ 12 tour (giai đoạn A).

## Phân vai

- Claude Code: soạn plan, viết file nhãn nháp, viết test lược đồ/phủ.
- Antigravity (ANTI): chạy lab, chạy test, chạy so sánh 3 mode, báo cáo cho developer. Đây là bước kiểm thử developer yêu cầu giao cho ANTI.
- Hai người gán nhãn độc lập: **chưa xác định**. Bước 6 của spec bị chặn, nên mọi báo cáo phải ghi "nhãn chưa độc lập".

## Nhiệm vụ (mỗi nhiệm vụ một commit nhỏ, TDD)

### T1. Lược đồ và test lược đồ (đỏ trước)
- File `tools/semantic-poc/v2/queries.v2.json`, mỗi mục: `id`, `group` (9 nhóm mục 4 spec), `query`, `relevance` {tourId: 0..3}, `reason`, `author: "AI"`, `expectEmpty`, `expectNoFilter`.
- Test (Application.UnitTests hoặc Python unittest, theo mẫu `SemanticPocTests`): ID tour tồn tại trong `tours.json`; điểm ∈ 0..3; có `reason` khi nhãn ≥ 1; query operator chỉ dùng điểm 3 hoặc 0; query rỗng có ít nhất 5 mục.
- Test phủ: mỗi tour 91001–91012 là đáp án (≥ 2) của ít nhất 2 query; mỗi nhóm đủ tối thiểu 3 query (nhóm 6 hoãn, nhóm 8 tối thiểu 5).
- Test bất biến: v1 không đổi (băm nội dung `queries.json`, `tours.json`).

### T2. Soạn nháp nhãn v2
- Áp dụng bảng sửa nhãn mục 3 spec vào v2 (không sửa v1). "khám phá Việt Nam" bỏ khỏi bộ chấm điểm.
- Mỗi nhãn có lý do dựa trên Title, Destinations, Operator.
- Test T1 chuyển xanh.

### T3. Bộ chạy so sánh (không đổi hành vi production)
- Script/harness đọc v2, gọi lab ở `127.0.0.1:5077` (endpoint dev, header `X-TM70-Dev-Key`) cho `mode=lexical|semantic|hybrid`.
- Tính nDCG@5, recall@5, precision@5, MRR theo nhóm và theo mode; bootstrap theo query cho khoảng tin cậy; tỷ lệ query rỗng vẫn có kết quả; phân bố cosine nhãn ≥ 2 so với nhãn 0.
- Xuất báo cáo markdown vào `docs/` (đường dẫn tương đối), ghi giới hạn nhãn chưa độc lập.

### T4. Xác minh
- `dotnet build`, `dotnet test` cho Application, Infrastructure, CandidatePoolReplay; Python unittest; v1 vẫn pass.
- Review theo mức độ giữa các nhiệm vụ.

## Giao ANTI kiểm thử

ANTI chạy theo thứ tự, ghi kết quả thật kể cả lỗi, không sửa script lab:
1. Dùng `pwsh` 7. Kiểm tra lab đang chạy (SQL, Qdrant, embedding, backend :5077); nếu không, khởi động theo ghi chú `tm70-semantic-lab-notes` (export hai khóa `TicketQr__*` ngẫu nhiên; tạo `dev-access.key` và `stack-identity.json` ở thư mục private ngoài repo, xóa key sau khi chạy).
2. Chạy lại baseline: unit test .NET, Python embedding-service, `Smoke-Search.ps1`, `Test-LocalDependencies.ps1`, `Test-LocalLifecycle.ps1`, 66 test tích hợp SQL.
3. Sau T1–T3: chạy test lược đồ/phủ, chạy so sánh 3 mode trên v2, đính kèm báo cáo.
4. Báo cáo cho developer: lệnh, SHA, số pass/fail/skip, bằng chứng còn thiếu, lỗi nền "Administrative notification delivery batch failed" (chưa điều tra).

Không dùng `docker compose down -v`. Không commit khóa, mật khẩu hay file private.

## Rủi ro và việc còn mở

- Hai người gán nhãn độc lập và ngưỡng kappa: chờ developer/BA. Chưa có thì v2 chỉ là tham chiếu.
- Giai đoạn B (60 tour), query Anh/trộn ngôn ngữ, chọn threshold/RRF: ngoài phạm vi.
- Ba khoảng trống script lab: đề xuất ticket riêng, không sửa trong ticket này.
