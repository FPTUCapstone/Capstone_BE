# Monthly Direct Commission automation — spec (pending approval)

## Decisions confirmed by developer (2026-11-30)

1. **Scope**: auto-issue applies to **all** Tour Operators with unbilled OperatorDirect revenue/credits in
   the closed period — no opt-in flag. Same blanket pattern as the existing Service Provider job.
2. **Overdue handling**: persist a real `Overdue` status + send a reminder notification. **No auto-lock**
   of the TO account (unlike Service Provider's BR-200 15-day lock). This is a deliberate difference from
   the Service Provider flow.
3. **Per-TO failure isolation**: if one TO fails to auto-issue (e.g. invalid/missing commission rate), skip
   it, write an audit log entry, and continue with the rest of the batch. One bad TO must never block the
   whole month's run.

This builds on the already-approved `to-monthly-commission-payment-spec.md` (TO proactively pays an issued
statement via platform payOS). This spec only adds **automatic issuance** and **automatic overdue
marking/reminder** on top of that; it does not change the payment, carry-forward, or statement-immutability
rules already approved there.

## Problem

`DirectCommissionStatement` (the Direct Payment / OperatorDirect commission statement) is currently:
- **Issued only manually**: `POST /api/v1/admin/commission-statements` →
  `IssueDirectCommissionStatementCommand`, requiring an Admin/Staff to pick a TO + period and submit it by
  hand, for every TO, every month.
- **Never marked overdue for real**: `DirectCommissionStatement.MarkOverdue(DateTimeOffset)` exists but is
  never called anywhere in the codebase. "Overdue" is only computed transiently at query time
  (`DirectCommissionAccess.EffectiveStatus`), so nothing is persisted and no reminder is ever sent.

This is inconsistent with the sibling system for commercial Service Providers
(`ServiceCommissionStatement` + `CommissionStatementLifecycleHostedService`), which already auto-generates
statements on the 1st of the month and auto-processes overdue statements daily (including an auto-lock this
spec intentionally does NOT replicate for TOs).

## Design

### 1. Extract the existing issuance logic for reuse (no behavior change for the HTTP endpoint)

`IssueDirectCommissionStatementCommandHandler.Handle` currently does an auth check
(`DirectCommissionAccess.Allowed(user, true)`) then runs ~120 lines of calculation or already-covered logic.
A background job has no `ICurrentUserService` (no HTTP request), so it cannot go through the command's auth
check. Rather than duplicate the calculation (high risk of the two implementations drifting), extract the
post-auth-check body into a new internal, reusable method:

```csharp
internal static class DirectCommissionStatementIssuer
{
    internal static async Task<Result<IssueDirectCommissionStatementResponse>> IssueAsync(
        IApplicationDbContext db, IDateTimeProvider clock, long tourOperatorUserId, string period,
        CancellationToken ct)
    // body = exactly what IssueDirectCommissionStatementCommandHandler.Handle does today,
    // after the DirectCommissionAccess.Allowed / ValidPeriod checks, unchanged line-for-line.
}
```

- `IssueDirectCommissionStatementCommandHandler.Handle` keeps its existing auth + period-format checks,
  then delegates to `DirectCommissionStatementIssuer.IssueAsync(...)`. The HTTP endpoint's behavior,
  response shape, and error codes are byte-for-byte unchanged.
- The new batch service calls `DirectCommissionStatementIssuer.IssueAsync(...)` directly (no `ICurrentUserService`
  dependency), after its own system-level eligibility check (candidate TO has a valid commission rate).

### 2. Candidate selection for the monthly batch

Target period = previous closed Vietnam calendar month (same rule as `CommissionStatementService`: on day 1
VN time, generate for the month that just ended).

Candidates: distinct `OperatorProfile.UserId` where `CommissionRate` is in `(0, 100]` (a statement cannot be
issued for an operator without a valid rate — this mirrors the existing `commission.invalid_operator` guard
in `IssueDirectCommissionStatementCommandHandler`). No further "has OperatorDirect bookings" pre-filter is
needed: `IssueAsync` itself is a safe no-op (`commission.no_eligible_base`) when a TO has nothing to bill,
so it is simpler and safer to attempt every TO with a rate than to duplicate the eligibility SQL.

For each candidate, call `DirectCommissionStatementIssuer.IssueAsync(db, clock, tourOperatorUserId, period, ct)`:

| Result | Treatment |
|---|---|
| `IsSuccess` | counted as generated |
| `commission.no_eligible_base` | expected no-op — counted as skipped, **not** logged as a problem |
| `commission.duplicate_period` | already issued (idempotency / re-run safety) — skipped silently |
| `commission.invalid_operator` | real problem (bad/missing rate) — **audit log entry**, skipped, batch continues |
| `commission.invalid_period` / `commission.payment_conflict` / any other failure or exception | **audit log entry** with the error code/message, skipped, batch continues |

The batch never aborts on a single TO's failure (confirmed decision #3).

### 3. Overdue marking + reminder (no auto-lock)

Runs daily (every tick, same as the Service Provider job's `ProcessOverdueStatementsAsync`):

1. Select `DirectCommissionStatements` where `CommissionAmountVnd > 0 AND Status IN (Issued, PaymentReported)
   AND DueDate < todayVn`.
2. For each: call `statement.MarkOverdue(nowUtc)` (persists `Status = Overdue` for real — closes the gap
   where this method is currently dead code) and `SaveChangesAsync`.
3. Queue one reminder `Notification` to `TourOperatorUserId`, **once per statement** (dedupe by checking for
   an existing `Notification` with the same `Type` + `RelatedEntityType = nameof(DirectCommissionStatement)`
   + `RelatedEntityId = statement.Id`, exactly like `CommissionStatementService.MarkOverdueAndQueueRemindersAsync`
   does). Content: statement code, period, amount (VND), due date, instruction to pay via the existing
   "Hoa hồng & Thanh toán" screen.
4. **No account lock, no refresh-token revocation** — explicitly out of scope per decision #2. A statement
   can stay `Overdue` indefinitely until paid or cancelled by Admin; this matches the already-approved
   payment spec's "no automatic paid-state backfill" principle — we only add visibility, not enforcement.

### 4. Scheduling

New hosted service, mirroring `CommissionStatementLifecycleHostedService` 1:1 in structure (separate file,
not shared, since the two commission systems are intentionally independent per the domain entity's own
doc-comment "Separate from ServiceCommissionStatement"):

```csharp
public sealed class DirectCommissionStatementLifecycleHostedService(
    IServiceScopeFactory scopes, ILogger<...> logger) : BackgroundService
{
    // 10-minute PeriodicTimer, same as CommissionStatementLifecycleHostedService.
    // On VN day == 1 and not already generated this period: call GenerateStatementsAsync.
    // Every tick: call ProcessOverdueStatementsAsync.
}
```

New service interface `IDirectCommissionStatementAutomationService` (scoped, registered in
`DependencyInjection.cs` next to the existing `ICommissionStatementService` registration) with:
```csharp
Task<DirectCommissionGenerationSummary> GenerateStatementsAsync(string? targetPeriod, CancellationToken ct);
Task<DirectCommissionOverdueSummary> ProcessOverdueStatementsAsync(DateTimeOffset? nowUtc, CancellationToken ct);
```

### 5. Database changes

**None.** No new columns, no new tables, no EF/SQL migration. Reuses `DirectCommissionStatement.MarkOverdue`
(existing method, currently unused), `IApplicationDbContext.Notifications` (existing table), and
`AuditLogs` (existing table, existing `AuditActionTypes`/`AuditEntityTypes` — a new action-type constant
string is added, e.g. `DirectCommissionAutoIssueFailed`, which is a C# constant, not a schema change).

### 6. Testing

- Unit tests for `DirectCommissionStatementIssuer` extraction: confirm the HTTP command handler's existing
  tests (if any) still pass unchanged — this is a pure refactor, not a behavior change.
- Unit tests for the new batch service: generates for an eligible TO, skips a TO with no eligible base
  without logging an error, skips + audit-logs a TO with an invalid rate, does not re-issue a period that
  already has a statement (idempotent re-run), continues the batch after one TO throws.
- Unit tests for overdue processing: marks `Overdue` and queues exactly one reminder notification per
  statement; a second run does not queue a duplicate reminder; a `Paid` statement is never touched; no
  account lock / token revocation occurs anywhere in this flow.

## Out of scope (explicitly, per confirmed decisions)

- No per-TO opt-in/opt-out flag.
- No automatic account lock or forced logout on overdue commission.
- No change to the TO-facing payment flow, carry-forward logic, or statement immutability rules already
  approved in `to-monthly-commission-payment-spec.md`.
- No commits, PR, push, or deploy without explicit developer approval at each gate, per standing instruction.

## Open question for developer before implementation plan

The audit log action-type constant and the new `Notification.Type` string need exact names. Proposed:
- Audit action type: `DirectCommissionAutoIssueFailed`
- Notification type: `DirectCommissionStatementOverdueReminder`

Confirm these names (or provide preferred ones) before the implementation plan is written.
