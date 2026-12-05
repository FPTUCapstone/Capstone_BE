# Backend regression plan for UC-28, UC-44, and UC-45

Status: Approved

Approved specification: [UC-28-44-45-be-regression-spec.md](../specs/UC-28-44-45-be-regression-spec.md)

## 1. Baseline on the feature branch

Verify the clean checkout of fix/linhnv-uc28-uc44-uc45 matches origin/develop.
Run the focused tests below in Release and the three full CI suites with isolated SQL Server and Redis 8.2 services. Record exit codes, test counts, failures, and skips before changing the handlers. Investigate baseline failures before starting implementation. Keep the running Web and its development database available.

## 2. UC-28 · F5-TC8 — Verified unmatched callback

- First add tests in tests/TripMate.Application.UnitTests/Features/Traveler/Payments/OperatorWebhookBindingTests.cs and tests/TripMate.Api.IntegrationTests/DirectPayment/OperatorWebhookAuditEndpointTests.cs. Verify an audit for a signed unknown order, successful registration acknowledgment, HTTP 500 on audit-write failure, and no payment or ticket side effects on redelivery. Keep existing invalid-signature, bound-channel, and matched-payment tests.
- Use the real webhook route and handler with a signed fixture. Inject the write failure only when saving the unmatched audit so the test exercises the acknowledgment order. Assert that the invalid-signature path records no unmatched audit, and that the matched path still reaches completion exactly once for a single delivery.
- Then edit src/TripMate.Application/Features/Traveler/Payments/Webhook/ProcessOperatorPayOsWebhookCommand.cs, src/TripMate.Application/Features/Traveler/Payments/Common/PaymentCallbackAudit.cs, src/TripMate.Domain/Common/AuditActionTypes.cs, and src/TripMate.Domain/Common/AuditEntityTypes.cs. Save a distinct audit action with channel ID, time, order code, and channel status after signature verification and before acknowledging. Use the existing exception middleware if the audit cannot be saved.
- Done when unmatched deliveries produce the audit and correct HTTP status, without calling payment completion. The audit excludes secrets, bank details, and raw payload.

## 3. UC-44 · F11-TC4 — Report tour ownership

- First add cases to tests/TripMate.Application.UnitTests/Features/Operator/Revenue/GetReport/GetOperatorRevenueReportQueryHandlerTests.cs and tests/TripMate.Api.IntegrationTests/Revenue/OperatorRevenueErrorContractTests.cs. Exercise a foreign ID and a missing ID, an owned tour with no revenue, and an omitted tour ID.
- At the API boundary, assert both the HTTP status and the public error code for the two denied filters. Include an owned tour with known revenue so an implementation that rejects or returns empty results for all filters cannot pass.
- Then edit src/TripMate.Application/Features/Operator/Revenue/GetReport/GetOperatorRevenueReportQueryHandler.cs. Check ownership before aggregation and use the existing access error mapping so foreign and missing IDs both return HTTP 403.
- Done when the API rejects foreign and unknown IDs while existing date validation, aggregation, pagination, and successful empty reports remain covered.

## 4. UC-45 · F12-TC8 — Reversed date range

- First add cases to tests/TripMate.Application.UnitTests/Features/Operator/Revenue/Exports/Create/CreateRevenueExportCommandHandlerTests.cs and tests/TripMate.Api.IntegrationTests/Revenue/OperatorRevenueErrorContractTests.cs. Test an eligible TO, a forbidden caller, a same-day request, and absence of export side effects for invalid dates.
- Test the combined invalid-date and forbidden-account case to lock down authorization precedence. At the API boundary, exercise the real handlers with the existing test host. Verify that an invalid request writes no export row and invokes neither the renderer nor the storage client. Use same-day data that would otherwise be exportable to test the equality boundary.
- Then edit src/TripMate.Application/Features/Operator/Revenue/Exports/Create/CreateRevenueExportCommandHandler.cs. Separate authorization from date validation and reuse the established HTTP 400 export validation mapping. Preserve other request validation and the existing success responses.
- Done when the eligible request returns HTTP 400 and creates no export, forbidden requests retain their existing authorization response, and valid requests retain current behavior.

## 5. Review and verification

Run red and green for each task before starting the next. The three red assertions must reproduce the actual gaps on the original handlers: a missing unmatched audit, HTTP 200 for a foreign tour filter, and HTTP 403 for a reversed export range from an eligible TO. Confirm HTTP status at the real route boundary. Review specification compliance and code quality independently for each implementation task. Reuse existing test fixtures and test-host patterns.

Focused commands:

    dotnet test tests/TripMate.Application.UnitTests -c Release --filter "FullyQualifiedName~OperatorWebhookBindingTests|FullyQualifiedName~ProcessOperatorPayOsWebhookHandlerTests|FullyQualifiedName~GetOperatorRevenueReportQueryHandlerTests|FullyQualifiedName~CreateRevenueExportCommandHandlerTests"
    dotnet test tests/TripMate.Api.IntegrationTests -c Release --filter "FullyQualifiedName~OperatorWebhookAuditEndpointTests|FullyQualifiedName~OperatorRevenueErrorContractTests"

Final gates:

    dotnet restore TripMate.slnx
    dotnet format TripMate.slnx --verify-no-changes --no-restore --include <changed C# files>
    dotnet test tests/TripMate.Api.IntegrationTests -c Release --no-restore --filter "Category=SqlServer" -- xUnit.ParallelizeTestCollections=false
    dotnet test tests/TripMate.Api.IntegrationTests -c Release --no-restore --filter "Category=Redis"
    dotnet test TripMate.slnx -c Release --no-restore --filter "Category!=SqlServer&Category!=Redis"

Record and compare the full-suite outcomes to the baseline using the TRX counters for each CI suite. Both SQL Server and Redis suites must execute at least one test with zero skips, failures, or unexecuted tests. Use local test services and simulated callbacks. Report any remaining baseline failures without changing unrelated features.
