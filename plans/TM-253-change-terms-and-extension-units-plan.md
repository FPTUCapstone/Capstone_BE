# TM-253 · Plan: agreed terms after a change

Spec: `specs/TM-253-change-terms-and-extension-units-spec.md` (approved 22/12/2026). Branch `fix/tm253-change-terms-and-extension-units` from `develop` `b98dbe05`. Baseline: the service filters of `TripMate.Application.UnitTests` pass 101/101.

| # | Task | Files | Verification | Done when |
|---|---|---|---|---|
| 1 | RED: regression tests for A (unit change, reverse, reschedule, second extension, 24 h edge, prepaid, legacy, no capacity, double accept) and B (slip after switch, edits while pending and after, hotline, failure paths, legacy pending switch, switch then extend) | `tests/…/ServiceProviderRequests/ServiceTermsAfterChangeTests.cs`, `ServiceChangeTests.cs` | Filtered `dotnet test` | The new tests fail for the reasons in the spec; existing tests still pass |
| 2 | Domain: `ServiceTerms.ServiceId`, `ServiceChange.TargetTerms`, `ServiceBooking.AgreedTerms()`; `DecideChange` applies target terms and refuses a legacy pending switch on a booking with terms | `ServiceTerms.cs`, `ServiceBooking.Changes.cs`, `ServiceBooking.Fulfilment.cs` | Domain tests in `ServiceChangeTests` | Green |
| 3 | Application: `PriceFor` uses the agreed unit; `ProposeAsync` captures target terms; view and slip read `AgreedTerms()` | `ServiceChanges.cs`, `ServiceTermsCapture.cs`, `CommercialServiceBookingHandler.cs` | Filtered unit tests | Green |
| 4 | SQL Server: propose, accept, then read the booking and slip with new requests; double accept on the real row version | `tests/TripMate.Api.IntegrationTests/DirectPayment/ServiceChangeTermsSqlServerTests.cs` | `TRIPMATE_SQLSERVER_TEST_CONNECTION` set, filtered integration run | Green, not skipped |
| 5 | Full verification: `dotnet format --verify-no-changes` on the changed files, `git diff --check`, the full Application and Infrastructure unit suites, the integration filters from the request | — | Commands in the request | All green; skips recorded |
