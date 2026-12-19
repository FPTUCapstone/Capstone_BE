# Kiểm thử thuê xe và lưu trú

Chỉ chạy với SQL Server thử có quyền tạo và xóa database tạm. Dùng bản Web tương ứng đã cài phụ thuộc và Chromium của Playwright. Các script ghi ảnh và nhật ký ra thư mục thử. Không dùng tài khoản thật.

## Next.js và Kestrel

Đặt biến môi trường cho tiến trình kiểm thử và Node trước khi chạy.

- TRIPMATE_SQLSERVER_TEST_CONNECTION dùng cho SQL Server thử của bộ integration test.
- TRIPMATE_WEB_ROOT là đường dẫn tuyệt đối đến thư mục Web chứa package.json.
- TRIPMATE_NEXT_FIXTURE là đường dẫn tuyệt đối tới thư mục trống mới bên ngoài kho mã nguồn.
- NEXT_UAT_PASSWORD là mật khẩu ngẫu nhiên riêng cho các tài khoản thử, dùng chung giữa host .NET và script trình duyệt. Không đưa vào biến NEXT_PUBLIC.
- UAT_BROWSER là đường dẫn đến Chromium nếu không dùng bản mặc định của Playwright.

Từ thư mục gốc Backend chạy `dotnet test tests/TripMate.Api.IntegrationTests --filter FullyQualifiedName~NextServiceHostTests`. Đợi fixture.json trong TRIPMATE_NEXT_FIXTURE. Kestrel lắng nghe ở 127.0.0.1 cổng 5317.

Trong terminal Web riêng, đặt TRIPMATE_WEB_ORIGIN bằng http://127.0.0.1:3317, TRIPMATE_API_BASE_URL bằng http://127.0.0.1:5317, NEXT_PUBLIC_API_URL bằng /api/v1 và TRIPMATE_ADMIN_SESSION_SECRET bằng 32 byte ngẫu nhiên mã hóa base64url không padding. Chạy `node node_modules/next/dist/bin/next dev -H 127.0.0.1 -p 3317`.

Trong thư mục này chạy tuần tự và kiểm tra mã thoát của từng lệnh.

```sh
node next-roles.cjs Vehicle
node next-roles.cjs Hotel
node next-bell.cjs            # hoặc: node next-bell.cjs Restaurant
```

Kịch bản nghiệm thu theo mã (nhà hàng, lưu trú, thuê xe; thanh toán tại chỗ, bảng kê, đổi đơn, vắng mặt, quá hạn) chạy bằng `node next-uat2.cjs <mã...|R|H|V|all>`. Kết quả từng mã, bước, mã đơn và ảnh ghi vào `uat2-results.json` trong thư mục fixture. Tài khoản: Traveler, Provider, Provider B (tài khoản đối tác khác cùng loại), Traveler khác, Staff và Staff thứ hai.

Lệnh thử nghiệm của host chỉ tác động database tạm: `arrival`, `late`, `soon`, `ended` đổi thời gian đơn; `stale` lùi mốc nhắc; `paydeadline`, `offerage` làm hết hạn; `rooms` đặt số phòng; `hold` tạo đơn giữ chỗ của khách khác; `addroom` thêm loại phòng; `itinerary` tạo lịch trình; `callback` phát lại callback payOS qua luồng ghi nhận thật; `lifecycle` chạy tác vụ nền một lần. Mỗi lệnh được ghi thành một bước trong kết quả.

Trong Git Bash, đặt `MSYS2_ENV_CONV_EXCL="NEXT_PUBLIC_API_URL;TRIPMATE_NEXT_FIXTURE;TRIPMATE_WEB_ROOT"` trước khi chạy Next.js, nếu không `/api/v1` bị đổi thành đường dẫn Windows.

Kiểm tra sáu nhật ký kết thúc bằng SUCCESS cho mỗi loại dịch vụ và hai cặp BELL PASS, PRIVATE PASS. Kết quả test host .NET riêng chỉ xác nhận host chạy và kết thúc được. Tạo tệp done trong TRIPMATE_NEXT_FIXTURE để host giải phóng database sau khi chạy, kể cả khi có lỗi. Dừng Next.js.

Thanh toán dùng Mock. Bộ thử đổi thời điểm bắt đầu và kết thúc trên đơn thử sau khi đặt để kiểm tra bàn giao. Mã biên nhận hoàn là dữ liệu giả lập.

## Kiểm tra thời điểm hoàn tất đơn xe (TM-253)

Khởi động host và Web như trên với thư mục mới. Đặt thêm `TRIPMATE_NEXT_OUTCOMES=1` cho host .NET trước khi chạy. Khi có cả `fixture.json` và `outcomes.json`, chạy `node next-outcomes.cjs` trong thư mục này. Dùng riêng một phiên cho kịch bản này vì các đơn đã xác nhận có thể trùng với thời gian thuê của kịch bản khác.

Kịch bản đăng nhập bằng tài khoản nhà cung cấp thử, kiểm tra danh sách trên máy tính và điện thoại, rồi mở chi tiết đơn chưa tới ngày nhận, đang thuê, đã đến hạn và có biên bản. Hai yêu cầu hoàn tất sai phải bị từ chối. Đơn đã trả được ghi nhận 600.000 đồng, hoa hồng 60.000 đồng. Đơn khách vắng có hoa hồng bằng 0. Kiểm tra mã thoát, nhật ký và ảnh trong thư mục thử. Kết thúc host bằng tệp `done` rồi dừng Next.js.

## Kiểm tra nhanh qua TestServer

Tạo thư mục trống bên ngoài kho cho TRIPMATE_ROLES_OUTPUT. Đặt TRIPMATE_ROLES_UAT là đường dẫn tuyệt đối đến roles.cjs. Giữ TRIPMATE_WEB_ROOT, UAT_BROWSER và TRIPMATE_SQLSERVER_TEST_CONNECTION. Chạy `dotnet test tests/TripMate.Api.IntegrationTests --filter FullyQualifiedName~ServiceRolesBrowserTests` từ gốc Backend với TRIPMATE_OPERATIONS bằng 1 cho quyết toán và 0 cho hủy. Chế độ này thay thế phiên đăng nhập và proxy bằng bộ nối kiểm thử.
