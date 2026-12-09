# TM-247 plan (BE)

1. Test trước: `tests/TripMate.Application.UnitTests/Features/Traveler/Bookings/Reminders/` (`TripReminderProcessorTests`, `TripReminderOptionsValidatorTests`). Red: chưa có namespace `Reminders`.
2. `Notification.TripDepartureReminderType`, `TripReviewReminderType`; `TripReminderOptions` + validator; `TripReminderProcessor`. Green.
3. `TripReminderBackgroundService`, đăng ký DI (Application + Infrastructure), mục `TripReminders` trong `appsettings.json` (`Enabled=false`).
4. Kiểm: unit test, build, khởi động host (integration test), `dotnet format --verify-no-changes` trên file thay đổi.

DoD: test PASS, mặc định không gửi gì, không đổi schema.
