# QA-P2-TM74-payment — spec v1

Batch 3 of the 2026-12-04 acceptance audit: the TM-74 (UC-28 Make Electronic Payment) P1
findings. Branch: `fix/qa-p2-tm74-payment`, created from `fix/qa-p1-tm82-be-validations`
(itself from `origin/develop` @ `0f8761a0`, which already contains PR #264 and #267). Target
merge for every batch remains `develop`, merged sequentially.

## 0. Sources verified this session — and why 2 of the original 4 findings are out of scope

- **P1-TM74-1 (silent money loss on a late-but-on-time webhook)**: re-read
  `PaymentCompletionProcessor.cs` in full. **Already fixed on `develop`** — commit `fb285a16`
  ("fix(payment): reconcile late direct payments and stop scheduled legacy payouts"), dated
  2026-12-03, **before** the 2026-12-04 audit ran. Lines 122-146 of the current file are exactly
  the `DirectRefundCase` creation path the audit asked for. The original audit report was already
  stale on this point. No action needed; not a task in this plan.
- **P1-TM74-4 (interaction with PR #252's Deposit/Balance work)**: checked `gh pr list` — PR #252
  (`feature/issue-251-tour-deposit-balance`) is still **open, unmerged**, owned by another
  contributor. Its code does not exist on `develop` and this branch does not build on top of it.
  Fixing an interaction with code that isn't merged risks either duplicating work already planned
  for that PR or creating a merge conflict with it later. **Out of scope for this batch** —
  revisit once #252 merges, as its own follow-up or as a fresh finding against the then-current
  `develop`.
- **P1-TM74-2 and P1-TM74-3 are confirmed real, verified by reading the current handlers in full
  this session** (not from the original audit's line numbers, which predate several merges) — see
  §1 and §2.

## 1. Defect — `CancelPaymentLinkCommandHandler` never cancels an OperatorDirect PayOS link

### 1.1 Problem

`CancelPaymentLinkCommand.cs:62-67` skips calling `paymentGateway.CancelPaymentLinkAsync(...)`
whenever `booking.PaymentFlow == PaymentFlow.OperatorDirect`, with a comment claiming
"OperatorDirect links were created with the TO's own credentials and cannot be cancelled via the
platform gateway; they expire naturally after the booking's payment window closes."

That claim is false as of the current code: `OperatorDirectPayOsGateway.CancelPaymentLinkAsync`
(`src/TripMate.Infrastructure/Services/Payment/OperatorDirectPayOsGateway.cs:84-104`) is fully
implemented — it calls PayOS's cancel endpoint using the operator's own `ClientId`/`ApiKey`
(`snapshot.ClientId`/`snapshot.ApiKey`), exactly the credentials the comment says can't be used.
`CreateOrReusePaymentLinkCommandHandler` already resolves this per-booking operator gateway via
`IOperatorPaymentGatewayFactory.Create(OperatorChannelSnapshot)` (its `ResolveGatewayAsync`,
lines 163-227) — the machinery to cancel an OperatorDirect link correctly already exists in this
codebase, `CancelPaymentLinkCommandHandler` just never calls it.

Consequence: a traveler who cancels an OperatorDirect checkout in the TripMate UI has their local
`PaymentTransaction` marked `Cancelled`, but the real PayOS payment link (hosted on the
operator's own PayOS account) stays live for the rest of its validity window. Anyone who still
has that checkout page/QR open can pay it — TripMate's own records say "cancelled" while the
operator's gateway still accepts the money, with no reconciliation path tying that late payment
back to the (by then) cancelled transaction the way `PaymentCompletionProcessor`'s
`DirectRefundCase` path handles a late *success* notification on an *expired* booking (§0's
P1-TM74-1 fix) — a *cancelled* transaction's late webhook is not covered by that same logic (needs
confirming against `PaymentCompletionProcessor`'s `Cancelled` case, which only flips the local
transaction state and does not create a `DirectRefundCase`).

### 1.2 Fix shape

1. `CancelPaymentLinkCommandHandler` needs the same gateway-resolution capability
   `CreateOrReusePaymentLinkCommandHandler` already has: inject `IOperatorPaymentGatewayFactory`,
   `IPaymentCredentialProtector`, and `PaymentOptions` (same three dependencies), and for an
   `OperatorDirect` booking, look up its `OperatorPaymentChannel` and decrypt credentials the same
   way `ResolveGatewayAsync` does, then call `operatorGatewayFactory.Create(snapshot)
   .CancelPaymentLinkAsync(...)` instead of skipping the call. For `PlatformCollectedLegacy`,
   behavior is unchanged (uses the injected `paymentGateway` as today).
2. **Decision: fail-closed**, mirroring the existing platform-gateway path exactly (both now
   behave the same way under a gateway error). If the operator's channel credentials cannot be
   resolved/decrypted, or the gateway call throws, return
   `PaymentErrorCodes.PaymentGatewayUnavailable` and leave the local transaction `Pending` —
   consistent with the platform path's existing `catch` at lines 78-84, and keeps TripMate's
   record and the real gateway state from ever diverging (a broken OperatorDirect channel
   blocking a cancel is a rare, already-reportable operational issue — the operator's channel
   being broken is itself something Staff needs to see, not something to silently route around).
3. No new error code needed — reuse the existing `PaymentErrorCodes.PaymentGatewayUnavailable`.

## 2. Defect — `CreateOrReusePaymentLinkCommandHandler` reads a stale `Booking` before its transaction

### 2.1 Problem

`CreateOrReuseAttemptAsync` (lines 65-91) calls `ResolveGatewayAsync` (loads `booking` via a plain
`FirstOrDefaultAsync`, no transaction) and only *afterward* opens
`dbContext.ExecuteInSerializableTransactionAsync(token => ClaimPaymentTransactionAsync(booking,
...))`. `ClaimPaymentTransactionAsync` checks `booking.PaymentExpiresAtUtc`/`booking.Status`
(lines 237, 239) directly off that same in-memory `booking` object — it is never re-queried
inside the transaction. A concurrent webhook that confirms or cancels the booking between
`ResolveGatewayAsync`'s read and `ClaimPaymentTransactionAsync`'s checks is invisible to this
handler: it can issue a brand-new payment link for a booking that has, by then, already been
paid or cancelled in the database.

The comment at line 72 ("Resolve gateway outside the serializable transaction (read-only channel
lookup)") correctly scopes *why the gateway resolution itself* is read-only and safe outside the
transaction (it only reads `OperatorPaymentChannels`, not `Bookings`) — but the `booking` object
it also returns is then reused inside the transaction as if it were read there, which is the
actual gap.

### 2.2 Fix shape

Re-query `booking` by id inside `ClaimPaymentTransactionAsync`, tracked, at the top of the
transaction (before the expiry/status checks), and fail fast if its `Status` is no longer
`PendingPayment` or its `PaymentStatus` is already `Paid` — the same precondition
`ResolveGatewayAsync` already checks once outside the transaction (line 178), now re-checked
*inside* it where it actually matters for correctness. The already-resolved `gateway`/`channel`
values from `ResolveGatewayAsync` remain valid to pass through unchanged (they depend on the
*operator's* channel, not the booking's live status) — only `booking` needs re-reading.

## 3. Acceptance criteria

1. Cancelling an OperatorDirect booking's payment link calls the operator's own PayOS gateway's
   cancel endpoint (verified via a fake `IOperatorPaymentGatewayFactory`/gateway recording the
   call), not just the local transaction state change.
2. A `CreateOrReusePaymentLinkCommand` that races a webhook confirming/cancelling the same
   booking detects the booking's real, committed state inside its transaction and refuses to
   issue a new link for an already-paid or already-cancelled booking.
3. New SQL Server integration tests (or equivalent) cover both 1 and 2 against a real database.
4. `dotnet test` stays green; no regression in existing Cancel/CreateOrReuse payment link tests.

## 4. Out of scope

- P1-TM74-1 — already fixed on `develop` (§0).
- P1-TM74-4 — depends on unmerged PR #252 (§0).
- Any change to `PayOsWebhookController`/webhook signature verification — untouched by this spec.
