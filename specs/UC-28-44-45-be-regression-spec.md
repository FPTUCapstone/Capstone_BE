# Backend regression specification for UC-28, UC-44, and UC-45

Status: Approved

Branch: `fix/linhnv-uc28-uc44-uc45` from `origin/develop`.

## Scope

- UC-28 · F5-TC8 records a verified operator payOS callback when no local transaction matches its order code.
- UC-44 · F11-TC4 enforces tour ownership for a filtered operator revenue report.
- UC-45 · F12-TC8 returns the validation status for a reversed export date range.
- The changes use existing Backend handlers, audit storage, request DTOs, and HTTP response conventions. No schema or Web UI change is required.

## UC-28 · F5-TC8

Endpoint: `POST /api/v1/payments/payos/channel/{channelId}/webhook`, with the existing `PayOsWebhookPayload` and acknowledgment response.

1. Continue to validate the signature with the existing key selection. For a signature-verified callback with no matching transaction, use a distinct action in `dbo.AuditLogs`. Associate the event with the payment channel ID and store the order code and channel status in structured audit detail. Retain receipt time and the unmatched reason. Support can filter by action or channel and inspect the order code in the detail. Exclude the raw payload, credentials, signature, and bank details.
2. Classify the event as unmatched. [payOS sends sample data to verify a webhook URL](https://payos.vn/docs/api/), and the current payload contract exposes no dedicated probe marker. Channel status provides context. It does not classify a delivery as a sample or as a real payment. The registration acknowledgment remains HTTP 200 when audit persistence succeeds.
3. Return the existing HTTP 200 acknowledgment after the audit is saved. If audit persistence fails, use the existing HTTP 500 error path. This also applies to the registration probe and can cause registration to fail while audit storage is unavailable. Provider retry timing and delivery count are outside the acceptance criteria. An unmatched event never creates a payment transaction, issues a ticket, or invokes payment completion.
4. Matched transactions continue through the existing channel, amount, currency, link, and success checks. Invalid signatures keep the existing rejection behavior. Funds still go to the Tour Operator through `OperatorDirect`.

Acceptance tests cover a ready channel with a signed unmatched event, a signed callback during registration, an audit-write failure, an invalid signature, and a matched payment. Verify that redelivering an unmatched callback never changes booking or payment state. Use the existing webhook suites to verify operator/channel binding, late payments, and payment completion.

## UC-44 · F11-TC4

Endpoint: `GET /api/v1/operator/revenue/report`, with the existing `GetOperatorRevenueReportQuery` and `OperatorRevenueReportResponse`.

1. Keep the existing role and approved/active account requirements. When an eligible TO supplies `tourId`, verify that the tour belongs to that TO before aggregating revenue.
2. Return HTTP 403 with the same error for a foreign tour and an unknown ID. This follows the access rule already used by the revenue export endpoint and avoids exposing whether another TO owns an ID.
3. Continue to return the current summary for an owned tour or an all-tours request. An owned tour with no records still returns a successful empty report. An inverted date range still returns HTTP 400.

Acceptance tests cover foreign, missing, owned, and omitted IDs, plus the existing date and authorization behavior.

## UC-45 · F12-TC8

Endpoint: `POST /api/v1/operator/revenue/exports`, with the existing `CreateRevenueExportRequest` and `RevenueExportResponseDto`.

1. Check the existing role and approved/active account requirements before reporting an invalid date range. For an eligible TO, return HTTP 400 with the existing export validation error when `endDate` precedes `startDate`. A signed-in account without access still receives HTTP 403. A caller without a valid session follows the existing authentication challenge.
2. An inverted date range does not create an export row, queue a job, render a report, or upload a file. Equal dates pass date-range validation and may still return the existing no-records response. Successful exports retain their HTTP 201/202 responses and the existing foreign-tour behavior.

Acceptance tests cover an inverted range for an approved TO, an inverted range for an unauthorized caller, a same-day request, and existing export workflows.

## Verification

First record the baseline on the clean feature branch. After specification and implementation plan approval, add regression tests before changing each handler. Assert the HTTP responses at the API boundary and the audit, payment, and export side effects in the relevant tests. Run the changed-file C# formatting check and the same Release suites as Backend CI, including SQL Server and Redis integrations with no skips when reporting full validation. Use isolated test services. Record failures or skips explicitly and compare any failure with the clean baseline.
