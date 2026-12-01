# UC-35 / F2-TC10 — Bàn giao tiếp tục ngày 30/11/2026

Trạng thái cập nhật 01/12/2026: **UC-35 / F2-TC10 đã hoàn tất QA trên các bản ghép develop được ghi trong báo cáo readiness**. Chưa merge, commit hoặc push. Các bảng dưới giữ lịch sử lượt tiếp nhận; kết quả cuối nằm ở mục bổ sung cuối file.

## Phạm vi và nguồn tiếp nhận

Tiếp tục thay đổi chưa commit của Antigravity trong cuộc trò chuyện
`a7e292d5-f02a-47e3-b468-ed3f2824dad5` — “Bổ Sung Cảnh Báo Lịch Trình Tour”.
Giữ các quyết định tại Amendment C của `specs/UC-35-create-tour-package-spec.md`
và kế hoạch `plans/UC-35-tour-travel-time-warnings-plan.md`.

| Repo | Worktree | Branch |
| --- | --- | --- |
| Backend | `uc35-travel-time-be` | `feature/uc35-tour-travel-time-warnings` |
| Web | `uc35-travel-time-fe` | `feature/uc35-tour-travel-time-warnings-web` |
| Mobile | `uc35-travel-time-mobile` | `feature/uc35-tour-travel-time-warnings-mobile` |

Đã fetch `origin/develop` cả ba repo. Không rebase hoặc thay thế các thay đổi
đang có; không trộn vào các worktree Messenger. Các file Golden scheduler đã
dirty trước khi tiếp nhận phải được bảo toàn sau khi chạy test.

## Nguyên nhân thiếu và phần triển khai có sẵn

Cơ chế cũ chỉ cảnh báo trùng POI và giờ mở cửa. Amendment C bổ sung phương tiện
nullable của tour và override từng chặng, tính thời gian còn lại sau khi tham
quan điểm A, ưu tiên tuyến Active đúng chiều/phương tiện rồi fallback routing
có cache và giới hạn request. Chỉ đánh giá chặng cùng ngày; không tự đổi lịch.

`insufficient_travel_time`, `travel_time_unreachable`, `travel_time_unverifiable`
là các mã ổn định. API trả điểm đi/đến, phương tiện, thời gian cần/có/thiếu,
nguồn và lý do dạng cấu trúc. GET/Create/Update/preview dùng cùng cơ chế.
Create/Update commit trước khi gọi provider; cảnh báo không chặn lưu Draft hoặc
tự thêm blocker cho submit-review.

## Lỗi được sửa trong lượt tiếp tục

- Backend: validator preview xử lý danh sách/điểm null và ngày vượt duration;
  phép tính available/shortfall dùng số 64-bit để tránh overflow; ngày vượt
  phạm vi lịch trả giờ mở cửa chưa biết; matrix sai kích thước trở thành
  provider unavailable. Bổ sung test 429/503, retry và SQL persistence.
- Web: dùng chữ ký nội dung để request không tự hủy do render mới; gắn kết quả
  với snapshot để loại cảnh báo cũ và kết quả trả muộn, kể cả save-vs-edit;
  tái sử dụng kết quả GET rỗng; chọn lịch Scheduled sớm nhất và giữ UTC thực;
  thêm retry khi HTTP 200 chứa cảnh báo provider unavailable. Điều khiển mới
  có vùng chạm và focus theo design system.
- Mobile: tăng epoch ngay lúc sửa trước debounce; xóa cảnh báo của chặng cũ;
  refresh khi sửa duration/departure; bỏ qua departure Cancelled; thêm retry
  khi HTTP 200 chứa cảnh báo provider unavailable. Test màn hình Antigravity
  đang dở được sửa finder giới hạn đúng inline/summary, không nới assertion.
- Mobile E2E phát hiện thêm lỗi controller của hộp thoại sửa điểm dừng bị
  dispose trước khi hiệu ứng đóng kết thúc, gây màn đỏ Flutter. Regression test
  tái hiện đúng lỗi; sửa bằng chờ `DialogRoute.completed` trước khi giải phóng
  controller của hộp thoại điểm dừng và lịch khởi hành. Toàn bộ page test sau sửa
  PASS 19/19; phải cài APK mới và kiểm tra lại trên emulator trước khi đóng lỗi E2E.

## Bằng chứng QA thật

Artifacts ngoài source sản phẩm:
`E:\A FPT\Capstone\qa-evidence\uc35-20261130`.
Không đưa file phiên đăng nhập hoặc SQL seed QA trong thư mục đó vào Git.

SQL Server cục bộ: `localhost,1433`, database riêng
`TripMate_UC35_QA_20261130_v2`. Tour QA có ID `1`; hai POI QA có ID `1`, `2`.
Không sử dụng dữ liệu production. Schema và toàn bộ migrations áp vào QA;
migration transport áp lặp hai lần thành công.

| Kiểm tra thật | Kết quả | Bằng chứng |
| --- | --- | --- |
| Create và GET: cần 120, có 15, thiếu 105 | PASS | `create-result.json`, `get-result.json` |
| Có 119 phút → thiếu 1 | PASS | `api-qa-results.json` |
| Có 120 hoặc 121 phút → hết cảnh báo thiếu | PASS | `api-qa-results.json` |
| Thiếu token routing: PUT và reload vẫn thành công, báo unverifiable | PASS | `api-qa-results.json` |
| PublicTransit thiếu tuyến; thiếu phương tiện | PASS | `api-qa-results.json` |
| Web đăng nhập Operator thật, hiển thị cảnh báo đúng chặng và tổng hợp | PASS | `web-live-results.json`, `web-warning-105.png` |
| Web tên POI dài, màn 390px không tràn ngang | PASS | `web-warning-mobile-width.png` |
| Web sửa B=11:00, lưu Draft, mở lại giữ giờ và không còn cảnh báo cũ | PASS | `web-live-results.json` |
| Web provider unavailable có retry; retry vẫn báo chưa xác minh và lưu được | PASS | `web-live-results.json`, `web-provider-unavailable.png` |
| Mobile emulator: đăng nhập Operator QA, danh sách/detail tour sở hữu, cảnh báo provider chưa xác minh | PASS một phần luồng | Quan sát CLI/semantics; AVD riêng UC35_QA |
| Mobile emulator: sửa giờ rồi lưu hộp thoại | FAIL trên APK cũ; source đã sửa, chờ recheck APK mới | `mobile-after-time-edit.png`, `mobile-dialog-red.log`, `mobile-dialog-green.log` |

Các test tích hợp mới đã chạy **2/2 PASS trên SQL Server thật**, kiểm tra
provider timeout vẫn lưu 201, idempotency replay cùng tour, GET/PUT tính lại,
lưu default/override và migration nullable idempotent. Factory provider có
kiểm soát trong integration test; không coi đây là live Mapbox E2E.

## Gate và giới hạn đang theo dõi

| Gate | Kết quả đã xác minh |
| --- | --- |
| Backend full build | PASS, 0 warning / 0 error |
| Backend warning focused | PASS, 29/29 |
| Backend SQL mới | PASS, 2/2 |
| Backend full suite | 9102 PASS, 1 FAIL, 943 NotExecuted/skip trong TRX. Test allocation bị FAIL đã chạy riêng lại PASS 1/1, không sửa assertion/baseline; không gọi lượt full suite ban đầu là PASS |
| Web dependencies, lint, typecheck | PASS; cần ghi kết quả gate cuối sau toàn bộ sửa |
| Web focused | PASS; hook, API/service, component và retry regressions |
| Web full suite | PASS: 484 files, 5095 passed, 5 skipped; `npm test -- --maxWorkers=1 --reporter=dot` |
| Web production build | PASS: `npm run build`; lint và typecheck cuối đều exit 0 |
| Mobile page tests sau lỗi E2E | PASS, 19/19; không đổi assertion/baseline để bỏ qua lỗi |
| Mobile format ban đầu | PASS, 1106 files, 0 changed |
| Mobile analyze cuối sau sửa dialog | PASS: không có issue, 155.9s; `mobile-final-analyze.log` |
| Mobile full suite | PASS: 3275 passed, 8 skipped; `flutter test --concurrency=1` |
| Mobile APK | Bản trước sửa dialog PASS; build bản chứa fix dialog INTERRUPTED tại checkpoint do giới hạn agent. Không coi là PASS/FAIL. API QA `http://10.0.2.2:5050`, heap 2GB/1 worker |

Các lượt full test ban đầu bị dừng do paging RAM khi Gradle, Flutter, Web và
.NET cùng chạy. Có timeout ở test Web ngoài UC35 trong các lượt đó; không
đánh dấu PASS, không nới timeout/disable test. Gate cuối dùng worker giới hạn.

Full SQL suite dùng cơ chế template backup hiện bị giới hạn bởi quyền ghi
thư mục backup SQL Server của máy. Không đổi ACL hệ thống; hai test SQL UC35
tạo database biệt lập và áp schema trực tiếp để kiểm chứng thực tế. Full suite
thông thường phải ghi rõ các SQL/Redis test bị skip khi không có biến môi trường.

Chưa xác minh live Mapbox với token hợp lệ, live HTTP 429/5xx hoặc mọi tổ hợp
accessibility/keyboard/reorder trên emulator. Không kết luận hoàn thành toàn
bộ yêu cầu cho tới khi các mục còn lại có kết quả rõ ràng.

## Bổ sung kết quả cuối — 01/12/2026

- Phạm vi hoàn tất: Amendment C / F2-TC10, không thay thế checklist release tổng thể của toàn bộ UC-35.
- Giữ nguyên ba worktree và code đã có; kiểm tra tích hợp bằng source export riêng. BE/Web ghép sạch; ba xung đột Mobile được giải quyết trong patch tích hợp, giữ cả luồng pending-change upstream và kiểm thử UC35.
- Backend bản ghép: build PASS, 0 warning/error; UC35 Common 60/60 PASS; full suite **9.535 PASS, 975 skipped/NotExecuted, 0 FAIL**. Allocation baseline giữ nguyên; failure lịch sử trong bảng trên không bị xóa hoặc sửa kết quả.
- Web bản ghép: **278/278 test feature PASS**, lint/typecheck PASS, production build PASS. Full suite trước đó 5.095 PASS / 5 skipped được bảo toàn, không cộng trùng vào lượt feature mới.
- Mobile bản ghép: **83/83 test feature PASS**, analyze không issue, APK x64 API QA build PASS. **6/6 nhóm emulator còn chờ PASS**: dialog hết màn đỏ; 120/15/105 và lưu/mở lại; B=11:00 hết cảnh báo cũ; provider unavailable retry/lưu; đảo chiều 120/15/105 thành 90/15/75 và không còn cảnh báo cũ; tên dài/bàn phím/cuộn/nhãn điều khiển.
- Lỗi SDK có khoảng trắng xử lý bằng alias SDK local. Export APK thiếu generated plugin registrant được sửa bằng `flutter pub get --offline --enforce-lockfile`; lockfile không đổi. Đây là sửa chuẩn bị môi trường, không đổi logic ứng dụng.
- Giữ policy hợp đồng upstream bật. Fixture operator QA được bổ sung một legacy-exemption có audit trong đúng database QA để phù hợp policy mới; không sửa user/tour hiện có hoặc code auth.
- AVD `UC35_QA` đã tắt bình thường, không wipe/clear userdata. Tour 1 vẫn Draft, Car, A→B, A=08:00/B=11:00. Bốn Golden dirty ban đầu không đổi hash.
- Giới hạn: TalkBack/full accessibility audit và live Mapbox với token thật chưa chạy. Timeout/429/5xx được kiểm tra bằng test có kiểm soát; live missing-token/retry/save đã xác minh. Các SQL/Redis test full suite cần cấu hình riêng vẫn skipped; real SQL UC35 2/2 trước đó được giữ nguyên.
- Báo cáo, commit đích, checksum APK, log/TRX, screenshot và patch đã kiểm chứng: `E:\A FPT\Capstone\qa-evidence\uc35-20261130\MERGE_READINESS.md`. Không commit/push/merge; không đưa fixture, session hoặc bằng chứng QA vào Git.
