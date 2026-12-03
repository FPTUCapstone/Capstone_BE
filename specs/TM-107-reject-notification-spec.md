# TM-107 follow-up: notify the Tour Operator when a tour is rejected (UC-60, SRS §3.9.7.2)

## Problem

`RejectTourCommandHandler` stores the decision and one `AuditLog`, but creates no notification.
Test report v3.3 `UC-60 F12-TC4` fails on this (BR-119, MSG195).

SRS §3.9.7.2 normal flow step 8 requires the owning Tour Operator to be notified with the reason.
Abnormal case 8.a2: if the notification cannot be delivered, the decision is kept and the
notification is queued for a retry.

## Scope

In scope: the first-time rejection of a `Pending` tour (`POST /api/v1/admin/tours/{tourId}/reject`).

Out of scope:
- Draft-version rejection (`RejectPendingChangeCommandHandler`, TM-82), which has its own no-retry rule.
- Approval notification behaviour (`TourApprovalNotice`), unchanged.
- Email or push delivery. The notice is in-app only, like the approval notice.
- Web and Mobile click-through (separate branches after this one).
- Backfilling notices for tours rejected before this change.

## Design

Same outbox pattern as the TM-106 approval notice, with its own table.

1. The reject handler adds one `TourRejectionNotice` row inside the existing serializable transaction,
   so the decision and the pending notice commit or roll back together.
2. A background worker polls every 5 seconds. For each due row it deletes the row and inserts the
   `Notification` in one transaction (no duplicates across replicas, nothing lost on failure).
3. On a persistence failure the row stays and is retried after 30 seconds. The tour stays `Rejected`.

### Table `commerce.TourRejectionNoticeOutbox`

| Column | Type | Note |
|---|---|---|
| `id` | `BIGINT IDENTITY` PK | A tour can be rejected, resubmitted and rejected again, so `tour_id` cannot be the key |
| `tour_id` | `BIGINT NOT NULL` | |
| `operator_user_id` | `BIGINT NOT NULL` | |
| `tour_title` | `NVARCHAR(200) NOT NULL` | Snapshot at decision time |
| `rejection_reason` | `NVARCHAR(500) NOT NULL` | Snapshot of the stored (trimmed) reason |
| `rejected_at_utc` | `DATETIME2 NOT NULL` | |
| `next_attempt_at_utc` | `DATETIME2 NOT NULL` | |

Index `IX_TourRejectionNoticeOutbox_Due (next_attempt_at_utc, id)`.
Migration: `database/migrations/20261202_tm107_tour_rejection_notice_outbox.sql`, idempotent.

### Delivered notification

| Field | Value |
|---|---|
| `UserId` | the tour's `OperatorUserId` |
| `Channel` | `InApp` |
| `Type` | `TourRejected` |
| `Title` | `Your tour package was rejected` |
| `Body` | `Your tour package "{title}" was rejected. Reason: {reason}` |
| `RelatedEntityType` / `RelatedEntityId` | `Tour` / tour id |

The longest body is about 760 characters; the column allows 1000.

## API contract

No change to the request, the response or the error codes.

## Acceptance criteria

1. A successful rejection stores exactly one pending notice with the operator, title and trimmed reason.
2. A failed or refused rejection (not Staff, invalid reason, tour missing, tour not `Pending`, save
   failure) stores no notice.
3. The worker turns a due notice into exactly one `TourRejected` notification and removes the notice,
   also with two workers running at once.
4. When the notification insert fails, the reject call still returns `200`, the tour stays `Rejected`,
   and the notice is delivered on a later attempt.
5. A tour rejected twice (after resubmission) produces two notifications, even if the first was still
   pending when the second rejection happened.
6. The operator sees the notification through `GET /api/v1/notifications`.

## Release

`develop` auto-deploys, and the new code writes to the new table inside the reject transaction.
The migration must be applied to Azure **before** the PR is merged, otherwise every rejection fails.
