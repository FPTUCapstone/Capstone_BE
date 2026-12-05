# QA-P2-TM74-payment — implementation plan v1

Spec: `specs/QA-P2-TM74-payment-spec.md` (self-confirmed, no open questions remain). Branch:
`fix/qa-p2-tm74-payment`, from `fix/qa-p1-tm82-be-validations`. Only 2 tasks — P1-TM74-1 is
already fixed on `develop` and P1-TM74-4 depends on unmerged work, both out of scope (spec §0).

---

## Task 1 — `CancelPaymentLinkCommandHandler` cancels the real OperatorDirect link

**Files:**
- `src/TripMate.Application/Features/Traveler/Payments/Cancel/CancelPaymentLinkCommand.cs`
- New: `tests/TripMate.Api.IntegrationTests/Payments/CancelOperatorDirectPaymentLinkSqlServerTests.cs`

**Change:**
1. Add `IOperatorPaymentGatewayFactory operatorGatewayFactory`, `IPaymentCredentialProtector
   credentialProtector`, `PaymentOptions paymentOptions` to the handler's constructor (same three
   `CreateOrReusePaymentLinkCommandHandler` already takes).
2. Replace the `booking.PaymentFlow != PaymentFlow.OperatorDirect` guard (lines 65-67) and its
   stale comment (lines 59-64) with branching logic: for `OperatorDirect`, resolve the operator's
   `OperatorPaymentChannel` (by the booking's `TourSchedule.Tour.OperatorUserId`, same query
   `ResolveGatewayAsync` uses), decrypt its credentials via `credentialProtector.Unprotect(...)`,
   build an `OperatorChannelSnapshot` (same fields, `ReturnUrl`/`CancelUrl` from
   `paymentOptions.PayOs`), and call `operatorGatewayFactory.Create(snapshot)
   .CancelPaymentLinkAsync(...)`. For `PlatformCollectedLegacy`, keep the existing
   `paymentGateway.CancelPaymentLinkAsync(...)` call unchanged.
3. Both branches fail-closed on any resolution/decryption/gateway error: return
   `Result.Failure<bool>(PaymentErrorCodes.PaymentGatewayUnavailable, "The payment link could not
   be cancelled. Please try again.")`, matching the existing platform-path catch block's message.
   If the operator channel row itself is missing entirely (deleted), treat that the same way —
   fail-closed, not a silent skip.
4. The subsequent `completionProcessor.CompleteAsync(...)` call (marks the local transaction
   `Cancelled`) only runs after the gateway cancel succeeds, for both flows — this already matches
   the existing platform-path ordering, just extend it to the new branch.

**Test scenario:** seed an `OperatorDirect` booking with a `Ready` `OperatorPaymentChannel` and a
`Pending` `PaymentTransaction`; use a fake `IOperatorPaymentGatewayFactory`/`IPaymentGateway` that
records whether `CancelPaymentLinkAsync` was called; call the handler; assert the fake gateway's
cancel was actually invoked (not skipped) and the transaction is `Cancelled` only after that call
succeeds. A second scenario: the fake gateway throws — assert the handler returns
`PaymentGatewayUnavailable` and the transaction stays `Pending` (fail-closed).

**Verify:** `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~CancelOperatorDirectPaymentLink"` — both red (against today's code, the first scenario's "was the gateway called" assertion fails) then green. `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~CancelPaymentLink"` — no regression (check the existing tests first — do they already fake a gateway for the platform path that needs extending, or none exist yet).

**Definition of done:** both scenarios pass against a real/faked gateway; existing Cancel tests
unaffected.

---

## Task 2 — `CreateOrReusePaymentLinkCommandHandler` re-reads `Booking` inside its transaction

**Files:**
- `src/TripMate.Application/Features/Traveler/Payments/Create/CreateOrReusePaymentLinkCommandHandler.cs`
- New: `tests/TripMate.Api.IntegrationTests/Payments/CreatePaymentLinkStaleBookingSqlServerTests.cs`

**Change:** in `ClaimPaymentTransactionAsync`, before the existing expiry check (line 237),
re-query `booking` by id with tracking (`dbContext.Bookings.FirstOrDefaultAsync(b => b.Id ==
booking.Id, cancellationToken)`) and use that fresh instance for every subsequent check and
mutation in the method (the parameter name can stay `booking` — reassign the local reference
right after the query, or shadow it, whichever reads cleaner given the rest of the method's
flow). If the booking's `Status` is no longer `PendingPayment` or its `PaymentStatus` is already
`Paid`, fail with the same `PaymentErrorCodes.PaymentBookingNotEligible` code
`ResolveGatewayAsync` already uses for this exact precondition (line 178-182) — this re-check is
the same rule, just moved to where it actually has transactional teeth.

**Test scenario:** seed a `PendingPayment` booking; start `CreateOrReusePaymentLinkCommandHandler.Handle`
but intercept between the (now-separated) gateway resolution and the transaction's start — use a
`SaveChangesInterceptor` barrier (same pattern as the TM-82/TM-110 concurrency tests) on a
concurrent `PaymentCompletionProcessor.CompleteAsync` call that confirms the booking to `Paid` in
between; assert the create-link call fails with `PaymentBookingNotEligible` instead of issuing a
new link for an already-paid booking. A second scenario covers the already-`Cancelled` case the
same way.

**Verify:** `dotnet test tests/TripMate.Api.IntegrationTests --filter "FullyQualifiedName~CreatePaymentLinkStaleBooking"` — red against today's code (new link issued anyway), green after the fix. `dotnet test tests/TripMate.Application.UnitTests --filter "FullyQualifiedName~CreateOrReusePaymentLink"` — no regression.

**Definition of done:** both race scenarios refuse to issue a stale link; existing create/reuse
tests unaffected.

---

## Task 3 — Review against spec, full regression pass

Re-read the diff against spec.md §1-§2. Confirm: no new error codes introduced; the fail-closed
decision (§1.2.2) is implemented symmetrically for both payment flows; `ResolveGatewayAsync`'s
outside-transaction read is still correct for what it actually needs to read (the operator
channel, not the booking) and only the booking-staleness gap is closed.

**Final full verification:**
```
dotnet build
dotnet test tests/TripMate.Application.UnitTests
dotnet test tests/TripMate.Infrastructure.UnitTests
dotnet test tests/TripMate.Api.IntegrationTests --filter "Category=SqlServer"
dotnet format TripMate.slnx --verify-no-changes --no-restore --include $(git diff --name-only --diff-filter=ACMR origin/develop HEAD -- '*.cs')
```
All green, zero regressions, format check clean.

---

## Finishing the branch

Commit after each task, run the full verification once at the end, push, and open a PR targeting
`develop` (same sequential-merge pattern as the prior batches) — no pause for confirmation
between tasks within this batch.
