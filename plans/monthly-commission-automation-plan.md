# Monthly Direct Commission automation — implementation plan

Approved scope: see `specs/monthly-commission-automation-spec.md`. Naming proposed there
(`DirectCommissionAutoIssueFailed` audit action type, `DirectCommissionStatementOverdueReminder`
notification type) is taken as confirmed by the spec approval; revisit only if the developer objects
during review.

1. [x] **Extract reusable issuance core (pure refactor, no behavior change)**
   - Move the body of `IssueDirectCommissionStatementCommandHandler.Handle` (everything after the
     `DirectCommissionAccess.Allowed` / `ValidPeriod` checks) into a new
     `internal static class DirectCommissionStatementIssuer` with
     `Task<Result<IssueDirectCommissionStatementResponse>> IssueAsync(IApplicationDbContext db,
     IDateTimeProvider clock, long actorUserIdForAudit, long tourOperatorUserId, string period,
     CancellationToken ct)`.
   - `IssueDirectCommissionStatementCommandHandler.Handle` keeps its auth/format checks, then calls
     `DirectCommissionStatementIssuer.IssueAsync(...)` and returns its result unchanged.
   - Red/Green: re-run existing tests touching this handler (if any under
     `tests/TripMate.Application.UnitTests` or integration tests referencing commission issuance) to confirm
     zero behavior change before moving on.

2. [x] **`IDirectCommissionStatementAutomationService.GenerateStatementsAsync`**
   - New file under `src/TripMate.Application/Features/Operator/CommissionStatements/`.
   - Determine target period = previous closed Vietnam calendar month (mirror
     `CommissionStatementService.GenerateStatementsAsync`'s period math), accepting an optional
     `targetPeriod` override for tests/manual re-run.
   - Candidates: distinct `OperatorProfile.UserId` where `CommissionRate` is in `(0, 100]`.
   - For each candidate, call `DirectCommissionStatementIssuer.IssueAsync`. Classify the result per the
     spec's table (`no_eligible_base`/`duplicate_period` = silent skip; anything else failing = audit log
     + skip; exception = catch, audit log + skip). Batch never aborts.
   - Write unit tests first (TDD): eligible TO generates a statement; TO with no eligible base is skipped
     without an audit entry; TO with invalid rate is skipped with an audit entry; re-running the same period
     is idempotent (no duplicate statement, no duplicate audit noise); one TO throwing does not stop the
     batch from processing the rest.

3. [x] **`IDirectCommissionStatementAutomationService.ProcessOverdueStatementsAsync`**
   - Same file/interface as task 2.
   - Select `Issued`/`PaymentReported` statements with `CommissionAmountVnd > 0` and `DueDate < todayVn`
     (Vietnam time), call `statement.MarkOverdue(nowUtc)`, persist.
   - Queue one `Notification` (`Type = DirectCommissionStatementOverdueReminder`,
     `RelatedEntityType = nameof(DirectCommissionStatement)`, `RelatedEntityId = statement.Id`) per
     statement, deduped against existing notifications of the same type/entity (mirror
     `CommissionStatementService.MarkOverdueAndQueueRemindersAsync`'s dedupe).
   - Explicitly do **not** touch `User.Status`, `RefreshTokens`, or any lock/audit-lock logic.
   - Unit tests first: statement past due gets marked `Overdue` + exactly one reminder queued; a second run
     does not duplicate the reminder; a `Paid` statement is never touched; no token/account mutation occurs
     anywhere in this path (assert explicitly, since this is the key behavioral difference from the Service
     Provider flow).

4. [x] **Hosted service + DI wiring**
   - New `DirectCommissionStatementLifecycleHostedService` (separate file), structurally mirroring
     `CommissionStatementLifecycleHostedService`: 10-minute `PeriodicTimer`, day-1-VN guard calling
     `GenerateStatementsAsync` once per period, every tick calling `ProcessOverdueStatementsAsync`.
   - Register `IDirectCommissionStatementAutomationService` (scoped) and the hosted service in
     `DependencyInjection.cs`, next to the existing commission-statement registrations.
   - Add the new `DirectCommissionAutoIssueFailed` constant alongside existing `AuditActionTypes` entries.

5. [x] **Review, verify, finish branch**
   - `dotnet build` and `dotnet test` for the touched projects (Application unit tests, any integration
     tests exercising `AdminCommissionStatementsController`/`IssueDirectCommissionStatementCommand`).
   - Confirm no EF/SQL migration was introduced (none expected — flag immediately if any generated diff
     touches `database/migrations/` or an EF model snapshot).
   - Re-read the diff once end-to-end for Clean Architecture dependency direction, `Result<T>` usage, and
     that `IssueDirectCommissionStatementCommandHandler`'s observable behavior is provably unchanged.
   - Stop and ask: merge / PR / keep / discard. No commit, push, PR, or deploy without that explicit go-ahead.

## Verification (30/11/2026)

- `dotnet build` (full solution): 0 warnings, 0 errors.
- `dotnet test tests/TripMate.Application.UnitTests`: 6450 passed, 0 failed, 0 skipped (6441 pre-existing +
  9 new: 5 for `GenerateStatementsAsync`, 4 for `ProcessOverdueStatementsAsync`).
- Baseline `MonthlyCommissionCalculationTests` (8 tests exercising `IssueDirectCommissionStatementCommand`
  end-to-end, including auth) re-ran unchanged after the extraction refactor — confirms no behavior change
  to the existing HTTP endpoint.
- No EF/SQL migration generated; `database/migrations/` untouched. No schema change.
- Diff is 2 modified files (`IssueDirectCommissionStatementCommand.cs` shrunk to auth-check + delegate,
  `DependencyInjection.cs` +6 lines for the new registrations) plus 4 new files (issuer, automation service,
  hosted service, test file). Unrelated auto-generated scheduling golden-snapshot timing JSON churn from
  running the full suite was reverted before this review.
- No commit, push, PR, or deploy performed.

## Follow-up fix found during post-implementation review (30/11/2026)

`SqlServerUserAdministrationNotificationOutboxStore.ClaimDueAsync` filters eligible email
notifications with a hardcoded `notification.type IN (...)` SQL allow-list. The new
`DirectCommissionStatementAutomationService.OverdueReminderNotificationType` was not in that list,
so the overdue reminder created by Task 3 would sit as `Pending` forever and never actually be
emailed. Fixed by adding the new type to the allow-list in
`src/TripMate.Infrastructure/Persistence/SqlServerUserAdministrationNotificationOutboxStore.cs`.
Verified with a new `[SqlServerFact]` integration test
(`ClaimDueAsync_IncludesDirectCommissionOverdueReminderEmails`) run against the local Docker SQL
Server container — both it and the pre-existing outbox test pass (2/2).

## Out of scope (unchanged from spec)

No per-TO opt-in flag, no auto-lock/forced logout on overdue, no change to carry-forward or statement
immutability rules, no schema changes.
