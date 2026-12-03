# TM70 semantic label v2 — bàn giao cho ANTI (kiểm thử và nghiệm thu)

- Ticket: TM-70, hạng mục semantic search, bộ nhãn v2. Actor: Implementation Agent (ANTI). Phạm vi: Backend (`Capstone_BE`), không Web/Mobile.
- Branch: `tm70-semantic-label-v2`. Kiểm tra trên commit `e6821fe3` (hoặc commit mới hơn của branch này, ghi rõ SHA khi báo cáo). Chưa push, chưa có PR.
- Spec/plan: `specs/TM70-semantic-label-v2-spec.md`, `plans/TM70-semantic-label-v2-plan.md`. Báo cáo số liệu của Claude Code: `docs/TM70-semantic-label-v2-report.md`.
- Quyết định developer 2026-12-03: bỏ qua bước hai người gán nhãn độc lập để có sản phẩm trước. Mọi kết quả phải ghi "nhãn AI, chưa độc lập".

## Việc ANTI làm
1. Dùng `pwsh` 7. Bật Docker Desktop; `docker start` ba container `tm70-semantic-e2e-dev-{sql,qdrant,embedding}-1` nếu đang dừng. Không dùng `docker compose down -v`.
2. Python (từ `services/embedding-service`, Python trong `.venv-semantic`): `python -m unittest test_protocol test_comparator test_request test_labels_v2 test_rating`. Kỳ vọng 18/18 pass.
3. So sánh ba mode: `python tools/semantic-poc/v2/evaluate_v2.py --output <đường dẫn ngoài repo>`. Kỳ vọng `status=measured`, `cleanup=deleted`; nDCG@5 xấp xỉ lexical 0,46, semantic 0,92, hybrid 0,95 (dao động nhỏ chấp nhận được, ghi lại số thật).
4. Baseline hồi quy: unit test .NET (Application, Infrastructure, CandidatePoolReplay) và 66 test tích hợp SQL (SemanticPoc, DevTour, TourSearch) theo biến môi trường trong `tm70-semantic-lab-notes`; `Smoke-Search.ps1`, `Test-LocalDependencies.ps1`, `Test-LocalLifecycle.ps1`. Script lab thiếu khóa `TicketQr__*`, `dev-access.key`, `stack-identity.json`: xử lý ngoài repo, không sửa script, xóa key sau khi chạy.
5. Xác nhận v1 không đổi (đã có test hash trong `test_labels_v2`) và `git diff develop -- tools/semantic-poc/queries.json tools/semantic-poc/tours.json tools/semantic-poc/demo.py` rỗng.

## Tiêu chí nghiệm thu (spec mục 8)
1. File nhãn v2 có lược đồ được test kiểm tra: đạt khi `test_labels_v2` pass.
2. Test phủ (mỗi tour là đáp án ≥ 2 query; mỗi nhóm đủ số tối thiểu): cùng test trên.
3. Có báo cáo so sánh ba mode kèm giới hạn "nhãn chưa độc lập": `docs/TM70-semantic-label-v2-report.md` và kết quả chạy lại của ANTI.
4. v1 và test hiện có giữ nguyên và vẫn pass: bước 2, 4, 5.

## Báo cáo ANTI trả lại
Lệnh đã chạy, SHA, số pass/fail/skip từng nhóm, file kết quả, lỗi gặp phải và cách xử lý, bằng chứng còn thiếu. Lỗi nền "Administrative notification delivery batch failed" ghi lại nếu xuất hiện; chưa điều tra.

## Còn mở (không chặn nghiệm thu này)
Hai người gán nhãn độc lập và kappa (gói tại `.tm70-scratch/rating-package`, công cụ `tools/semantic-poc/v2/rating.py`); giai đoạn B 60 tour; query Anh/trộn ngôn ngữ; chọn ngưỡng và trọng số RRF; sửa ba chỗ lệch script lab (đề xuất ticket riêng).
