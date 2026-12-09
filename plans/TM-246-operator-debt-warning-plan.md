# TM-246 plan (BE)

1. Test trước: `tests/TripMate.Application.UnitTests/Features/Payouts/Reads/OperatorOutstandingDebtQueryTests.cs` (11 case). Red: không biên dịch vì chưa có handler.
2. `src/TripMate.Application/Features/Payouts/DailySettlement/Reads/GetOperatorOutstandingDebtQuery.cs` (query, DTO, handler). Green.
3. Endpoint `GET outstanding-debt` trong `OperatorPayoutSettlementsController`; `tests/TripMate.Api.IntegrationTests/Payouts/OperatorOutstandingDebtEndpointTests.cs` (401/403/200).
4. Kiểm: `dotnet test` (unit + integration), `dotnet format --verify-no-changes` trên file thay đổi.

DoD: các test trên PASS, không đổi file ngoài danh sách, không đổi schema.
