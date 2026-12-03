# TM-89: diagnose "check-in audit journal unavailable" root cause in logs

Status: draft for approval, 2026-12-03.
Base: `develop` at `2cd00de7`. Scope: logging/diagnostics only, plus one FE display fix. No behavior change to check-in results.

## 1. Problem

Production QA reported every QR scan on the Tour Operator check-in screen (UC-43 / TM-89) failing with the generic
`MSG127` message ("Chưa thể xác nhận điểm danh" on mobile), for every ticket, including freshly generated valid QR codes.

Root cause traced in code: `CheckInTravelerCommandHandler.Handle` requires a durably confirmed audit admission
(`IsDurablyConfirmedAsync`, handler line 53) before it reads the QR, ticket, or booking at all. That call goes to
`ICheckInAuditJournal.AppendAsync`. Two paths both resolve to `CheckInAuditWriteResult.Unavailable` today with **no log
line at all**:

1. `DependencyInjection.cs` registers `UnavailableCheckInAuditJournal` (a stub that always returns `Unavailable`)
   when `CheckInAuditJournal:Enabled` is `false` — the shipped default in `appsettings.json`. This is a deliberate
   fail-closed choice ("Production rollout must enable the journal only after AOF durability is proven"), not a bug.
2. `RedisCheckInAuditJournal.AppendAsync` (line 29-32) returns `Unavailable` immediately, with no log, when
   `options.Enabled` is `true` but `connection.IsConnected` is `false` (Redis reachable at startup, dropped since).

Both collapse into the same symptom (MSG127 on every scan) and are indistinguishable from each other, and from the
already-logged `Uncertain` case (append attempts exhausted with `RedisException`/`TimeoutException`, line 58-75), by
anyone reading logs or metrics. An operator cannot tell "nobody turned the journal on for this environment" from
"Redis was on and died" from "Redis is flaky" without attaching a debugger.

This is why the production screenshot shows every field as "Không có thông tin" / "Không xác định": the handler
returns before it ever loads the ticket, so `CheckInFailure` carries no `bookingCode`/`passengerName`/`ticketCode`.

## 2. Goal and non-goals

Goal: when a check-in scan is rejected because the audit journal was unavailable, the server log unambiguously states
which of the three causes applied, so an operator reading production logs (no debugger, no repro) can tell:
- "disabled by configuration" (expected until Redis AOF durability is sign-off; action: enable intentionally), vs.
- "enabled but not connected at call time" (action: check Redis/network now), vs.
- "enabled, connected, but every append attempt failed" (already logged per-attempt; add one summary line after the
  retry loop so it's visible without correlating N warning lines).

Also fix the one FE display defect this surfaced: when `CheckInFailureKind` is `network` or `system`, the result
banner currently still prints "Mã đơn đặt tour: Không có thông tin" / "Tên hành khách: Không có thông tin" /
"Trạng thái vé: Không xác định" as if those were real fields with missing data. They are not applicable in this
failure mode (the handler never read them). The banner should omit those lines entirely for `uncertain` failures and
keep only the explanatory message.

Non-goals (kept out on purpose, per the user's decision this session):
- Do NOT flip `CheckInAuditJournal:Enabled` to `true` in any `appsettings*.json`, and do NOT change the DI fail-closed
  behavior in `DependencyInjection.cs:469-474`. Enabling the journal on a real environment is an infrastructure/ops
  decision (Redis AOF durability sign-off) explicitly out of this change's scope.
- No change to `CheckInTravelerCommandHandler`'s control flow, error codes, or the `MSG127` contract.
- No change to retry counts, timeouts, or `CheckInAuditJournalOptions` defaults.
- No new metrics/alerting pipeline — only structured log lines using the existing `ILogger`.

## 3. Design

### 3.1 `UnavailableCheckInAuditJournal` (disabled-by-configuration path)

Add an `ILogger<UnavailableCheckInAuditJournal>` and log once per call at `Warning`, stating the journal is disabled
by configuration and this check-in attempt was rejected as a result. Example:

```csharp
_logger.LogWarning(
    "Check-in audit journal is disabled by configuration (CheckInAuditJournal:Enabled=false); " +
    "rejecting check-in attempt {ScanAttemptId} as unavailable (MSG127). This is expected until the journal " +
    "is deliberately enabled for this environment.",
    auditEvent.ScanAttemptId);
```

### 3.2 `RedisCheckInAuditJournal.AppendAsync` early-return (connected-but-down path)

At line 29-32, log at `Error` before returning `Unavailable`, distinguishing "disabled" from "not connected":

```csharp
if (!options.Enabled)
{
    _logger.LogWarning(
        "Check-in audit journal append skipped: disabled by configuration for event {EventId}.",
        auditEvent.EventId);
    return CheckInAuditWriteResult.Unavailable;
}
if (!connection.IsConnected)
{
    _logger.LogError(
        "Check-in audit journal append skipped: Redis connection is not connected for event {EventId}. " +
        "Journal is enabled but the multiplexer reports disconnected.",
        auditEvent.EventId);
    return CheckInAuditWriteResult.Unavailable;
}
```

(Splitting the combined `if` into two keeps each cause's log distinct; this branch is reachable in practice only via
the second condition since this class is never constructed when `Enabled` is `false`, but keep both for defensive
correctness and in case construction logic changes later.)

### 3.3 Retry-loop exhaustion summary (already-logged-per-attempt path)

After the `for` loop in `AppendAsync` (line 76, right before `return lastResult;`), add one summary line when the
loop exhausted attempts without `Confirmed`/`Conflict`:

```csharp
_logger.LogError(
    "Check-in audit journal append exhausted {MaxAttempts} attempts for event {EventId}; last result={LastResult}.",
    options.MaxAppendAttempts,
    auditEvent.EventId,
    lastResult);
```

### 3.4 FE: `check_in_result_banner.dart` — don't render N/A fields for uncertain failures

In `_failureFields` (or equivalent in the current file), when `uncertain` is `true` (kind is `network` or `system`),
return only the explanatory text and timestamp — omit the "Mã đơn đặt tour", "Tên hành khách", "Số lượng hành khách",
and "Trạng thái vé" lines, since the server never reached the point of knowing them. Keep those lines for the
non-uncertain rejection reasons (`invalidQr`, `ticketNotFound`, `alreadyUsed`, etc.) where the server did resolve the
ticket/booking before rejecting and the fields are real (if present) or genuinely show "Không có thông tin" for an
optional field the server did look up but didn't find.

## 4. Approaches considered

| Option | Verdict |
|---|---|
| A. Add log lines at each `Unavailable`-return site, keep behavior identical (this spec) | Chosen: zero behavior risk, directly answers "why did this fail" from logs alone. |
| B. Add a dedicated metric/counter per cause | Useful long-term but needs a metrics sink decision; deferred, out of scope for this diagnostic pass. |
| C. Return a different error code per cause to the client | Rejected: changes the UC-43 contract (`MSG127` is the documented abnormal-case code) and the mobile client would need new cases; this is an internal diagnosability gap, not a client-facing one. |

## 5. Tests (TDD, written first)

`tests/TripMate.Infrastructure.UnitTests/Services/Audit/`:
- `UnavailableCheckInAuditJournalTests.AppendAsync_LogsWarningAndReturnsUnavailable` — construct with a test logger
  (or `NullLogger` + a custom `ILogger` capture), assert one `Warning`-level log entry mentioning the event id, and
  that the method still returns `Unavailable`.
- Existing `RedisCheckInAuditJournalTests` (or equivalent) gains:
  - `AppendAsync_WhenDisabled_LogsWarningAndReturnsUnavailableWithoutRedisCall` (if a disabled instance is
    constructible in test; otherwise cover via the split branch directly if testable).
  - `AppendAsync_WhenNotConnected_LogsErrorAndReturnsUnavailable`.
  - `AppendAsync_WhenAttemptsExhausted_LogsSummaryError` — reuses the existing fixture that forces `Uncertain` for
    `MaxAppendAttempts` tries, asserts the new summary log fires exactly once (not per-attempt again).

Mobile (`test/features/operator_check_in/`):
- `check_in_result_banner_test.dart` (or add to existing widget test): for a `CheckInFailure(kind: .system)` /
  `(kind: .network)`, assert the rendered widget tree does NOT contain "Mã đơn đặt tour", "Tên hành khách", "Số lượng
  hành khách", or "Trạng thái vé" text, but DOES contain the "Chưa thể xác nhận điểm danh" explanation. For
  `kind: .invalidQr` / `.alreadyUsed`, assert those field lines are still present (regression guard).

## 6. Acceptance

- New BE unit tests pass; each fails before the corresponding log line is added (red → green).
- `dotnet build` clean, repo formatting/final-newline checks pass.
- Existing `CheckInAuditHttpSqlFailureTests`, `RedisCheckInAuditJournalTests` (or current name), and the check-in
  handler test suite pass unchanged — no behavioral assertions in this spec change existing pass/fail outcomes.
- Mobile: `dart format --set-exit-if-changed .`, `flutter analyze`, `flutter test` pass; new banner test fails before
  the fix, passes after.
- Manual local verification (see runbook below): with a local Redis container stopped vs. running vs.
  `CheckInAuditJournal:Enabled=false`, confirm the three distinct log messages appear as designed, and confirm a full
  successful QR scan end-to-end when the journal is enabled and Redis is healthy.

## 7. Risks

- Logging at `Error` for "not connected"/"attempts exhausted" on an environment that intentionally runs with the
  journal disabled must not fire — guarded because that path only logs `Warning` via `UnavailableCheckInAuditJournal`,
  which is the only journal implementation registered when disabled; `RedisCheckInAuditJournal` is never constructed
  in that configuration (`DependencyInjection.cs:469-474`), so its `Error` logs only fire when `Enabled=true`.
- Log volume: every scan during a real outage logs one `Warning`/`Error` line per attempt, same as today, plus one
  summary line. Negligible increase, no PII in the added messages (event id and schedule/operator ids only, already
  logged elsewhere in the handler).
