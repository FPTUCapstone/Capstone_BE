# UC-10: lý do chọn điểm hiện tiếng Anh sau khi xếp lại

Trạng thái: **chờ duyệt** (12/12/2026). Phạm vi: Backend. Web và Mobile không đổi.

## Lỗi

Sau khi xếp lại, sửa thứ tự hoặc bỏ điểm, Web và Mobile hiện "Mandatory location" và "Suggested nearby location".

Nguyên nhân: bản lịch mới sau khi sửa không có `friendlyExplanation`, nên client hiện `recommendationReason`. Với kế
hoạch theo thứ tự cố định, trường này là mã nội bộ tiếng Anh của bộ xếp lịch.

## Hành vi mong muốn

| Mã của bộ xếp lịch | Người dùng đọc |
| --- | --- |
| `Mandatory location` | Điểm bạn đã chọn |
| `Suggested nearby location` | Vừa thời gian chuyến đi |

- Dịch khi lưu, khi trả response tạo lịch, và khi đọc chi tiết lịch (nên các lịch đã lưu tiếng Anh cũng hiện đúng).
- Lý do khác (lý do theo sở thích, chữ của nhà điều hành tour, nghỉ trưa) giữ nguyên.
- Bộ xếp lịch và `GeneratedItineraryInvariantValidator` vẫn dùng mã tiếng Anh. Không đổi schema, không migration.

Cùng cách làm với `RestStopReasons`; hai câu tiếng Việt là câu đang dùng trong `PersonalizedVisitReasons`.

## Ngoài phạm vi

Giữ lại câu giải thích của AI từ bản trước khi xếp lại.

## Công việc

1. Test: mapper, chi tiết lịch, response tạo lịch; cập nhật hai test đang khóa chuỗi tiếng Anh.
2. `StopReasons.ForTraveler` và dùng ở ba chỗ trên.
3. `dotnet build`, `dotnet test`, `dotnet format --verify-no-changes`.
