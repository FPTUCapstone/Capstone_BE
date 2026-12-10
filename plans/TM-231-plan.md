# TM-231 — Implementation Plan

Spec: [`specs/TM-231-spec.md`](../specs/TM-231-spec.md) (APPROVED 08/12/2026, edge-case rules §12)
Branch/worktree: `feature/tm231-unified-service-booking` @ `D:/CapStone/.worktrees/tm231-be`, base `origin/develop` `e604554e`
Status: **APPROVED 08/12/2026** by Mai Nguyễn Tiến Đạt

## 0. Baseline (08/12/2026, before any change)

| Check | Result |
|---|---|
| `dotnet build TripMate.slnx -c Release` | PASS, 0 warnings |
| `TripMate.Infrastructure.UnitTests` | PASS 1494, skipped 5 |
| `TripMate.Application.UnitTests` | **1–2 FAIL pre-existing** (7320 pass, run 1: 2 fail; run 2: 1 fail): `Admin.AuditLogs.GetDetail.AuditLogOutcomeTests.Queries_ExposeRecordedOutcomeAndBusinessReason(Failure)` — `Reason` = `[REDACTED]`. Outside TM-231 (audit redaction), looks flaky. **Not fixed here**; every slice must show "no *new* failure" against this list. |
| `TripMate.Api.IntegrationTests` | NOT_RUN at baseline (needs SQL Server container) — run per slice, see §3 |

## 1. Rules applied to every task

- TDD: write the failing test first (Red), commit nothing until Green + refactor. A test written after its code → delete the code and redo it.
- Each task ends with: the focused test command (listed), then `dotnet build -c Release`, then the full Application + Infrastructure unit suites, then a two-pass self-review (spec compliance → code quality, AGENTS §1.2 step 4). A **Critical** finding blocks the next task.
- Domain: no public setters; transitions are `Try*`/guarded methods returning `bool`; constants on the entity (no magic strings).
- Handlers: `Result<T>`; mutations inside `db.ExecuteInTransactionAsync` + `ClearTrackedEntities()` + booking/availability locks + RowVersion; `DbUpdateConcurrencyException` → `VersionConflict` (B10).
- New entity → `IApplicationDbContext` member + **every** implementation/test fixture (`rg -n ':.*IApplicationDbContext' src tests -g '*.cs'`) gets the `DbSet`, a key, or an explicit `Ignore` (AGENTS §4 / PR #213 lesson).
- Datetimes: `.AsUtcDateTime2()` in every EF configuration.
- Before each PR: `dotnet format TripMate.slnx --verify-no-changes --no-restore --include <changed .cs>`.
- No commit/push/PR without the developer's explicit go-ahead (AGENTS §5.1).

## 2. Tasks

Legend: **Edge** = spec §12 ids covered by the task's tests. UT = `tests/TripMate.Application.UnitTests`, IT = `tests/TripMate.Api.IntegrationTests`.

### Slice A — Nearby services (PR 1)

| # | Task | Files | Tests (Red first) | Edge |
|---|---|---|---|---|
| A1 | `GetNearbyCommercialServicesQuery` + validator (constants: `DefaultRadiusKm=5`, `MaxRadiusKm=20`, `CoordinateDecimals=3`, reuse Explore page bounds & categories) | `src/TripMate.Application/Features/CommercialServices/Nearby/{GetNearbyCommercialServicesQuery,Validator}.cs` | UT `Features/CommercialServices/Nearby/NearbyValidatorTests.cs`: lat/lng bounds incl. ±90/±180 exact, one-coordinate-only, NaN/Infinity, radius 0/-1/20/20.0001/missing, bad category, page bounds | N1, N2 |
| A2 | Handler: rounding, `LocationBounds` prefilter (antimeridian), exact `GeoDistance` cut, eligibility filter reused from `Services(null)`, order `distance, id` (`bookingMode` moved to B5b, decision 08/12/2026) | `.../Nearby/GetNearbyCommercialServicesQueryHandler.cs`, `NearbyCommercialServiceDto.cs` | UT `NearbyHandlerTests.cs`: rounding applied before distance; point inside box but outside radius excluded; across-antimeridian match; tie → id order; page 2 stable; no POI / inactive POI / inactive provider / locked account / MustChangePassword / Unavailable excluded; empty → empty page | N3–N5, N7 |
| A3 | Endpoint `GET /api/v1/commercial-services/nearby` (AllowAnonymous), query names `lat` / `lng` (spec §7) bound in the controller | `src/TripMate.Api/Controllers/V1/PublicCommercialServicesController.cs` | IT `CommercialServices/NearbyCommercialServicesEndpointTests.cs`: 200 anonymous, 400 problem details (incl. `latitude`/`longitude` not accepted), no raw coords in response/log | N1, N3, N7 |

### Slice B — Schema, lifecycle, policy, hotel request, capacity hold (PR 2)

| # | Task | Files | Tests | Edge |
|---|---|---|---|---|
| B1 | SQL migration + rollback (columns, CHECKs, `ServicePaymentAttempts`, `ServiceOffers`, filtered unique indexes, status CHECK widened). Guard each step with `IF COL_LENGTH/OBJECT_ID/INDEXPROPERTY`. Update `database/README.md` migration list | `database/migrations/20261208_tm231_unified_service_booking.sql`, `database/migrations/rollback/20261208_tm231_unified_service_booking_rollback.sql` | IT `ServiceProviderRequests/Tm231MigrationSqlServerTests.cs`: apply twice = no error; existing row defaults; CHECK rejects `Deposit` w/o pct and pct 9/91; rollback restores | B1 |
| B2 | Domain: `CommercialService.SetPaymentPolicy`; constants `PaymentPolicy*`, `MinDepositPercent=10`, `MaxDepositPercent=90` | `src/TripMate.Domain/Entities/CommercialService.cs` | UT `CommercialServices/CommercialServiceTests.cs` (+cases) | B2 |
| B3 | Domain: `ServiceBooking` new fields/statuses, snapshot factory (`CreatePendingRequest` overload with policy), `AmountDueOnline` calc, `TryAccept(now, minimumWindow)` → `AwaitingPayment`/`Confirmed`, `PaymentDeadline`, `TryExpirePayment`, keep old `TryDecide` behaviour for PayAtVenue; `SetOutcome` base per P7 | `src/TripMate.Domain/Entities/ServiceBooking.cs` | UT `ServiceProviderRequests/ServiceBookingLifecycleTests.cs` (+): every allowed/forbidden transition table-driven; deposit floor (e.g. 333,333×30% = 99,999); due < 2,000 rejected; window exactly 30 min allowed / 29:59 rejected; deadline = min(+24h, start); commission base Full/Deposit = TotalPrice, PayAtVenue = ActualAmount, NoShow = 0 | B3, B4, B8, P7 |
| B4 | EF configs + `IApplicationDbContext` + all fixtures | `Persistence/Configurations/{CommercialService,ServiceBooking}Configuration.cs`, new `ServicePaymentAttemptConfiguration.cs`, `ServiceOfferConfiguration.cs`, `IApplicationDbContext.cs`, every test context | Full build + all unit suites green | — |
| B5 | Provider payment-policy endpoints (GET/PUT) with channel check | `Features/CommercialServices/PaymentPolicy/*`, `CommercialServiceBookingController.cs` | UT `PaymentPolicyHandlerTests.cs`: owner only; pct rules; Full w/o Ready channel → 409; Disabled channel → 409; PayAtVenue always allowed | B2, B9 |
| B5b | Nearby (N6, moved from A2): add `bookingMode`, `paymentPolicy`, `depositPercent` to `NearbyCommercialServiceDto`; `ContactOnly` when policy is `Full`/`Deposit` and the provider channel is not `Ready`, else `Request` | `Features/CommercialServices/Nearby/{GetNearbyCommercialServicesQueryHandler,NearbyCommercialServicePageDto}.cs` | UT `GetNearbyCommercialServicesQueryHandlerTests.cs` (+): PayAtVenue → Request; Full/Deposit + channel Ready → Request; Full/Deposit + channel not Ready/Disabled/none → ContactOnly; deposit pct echoed only for Deposit | N6 |
| B6 | Submit: allow Hotel (SB-02 normalization, nights, rooms ≤ capacity), snapshot policy, `AmountTooSmall`, `DuplicateActiveRequest`, capacity counts `Confirmed+AwaitingPayment` for all occupied days | `Booking/CommercialServiceBookingHandler.cs` (`CountConfirmedAsync` → `CountHeldAsync`) | UT `CommercialServiceBookingHandlerTests.cs` (+): hotel 0/1/30/31 nights; check-in today-but-past-14:00 rule; offset input `+00:00` vs `+07:00` same VN date; rooms > capacity; duplicate active (different key) → 409, same key replay → original; AwaitingPayment holds slot; multi-day vehicle day-2 conflict | B3–B7 |
| B7 | Accept (decision): prepaid → `AwaitingPayment`, window check, channel re-check, **all occupied days locked ascending**; slot publish counts holds | `ServiceProviderRequests/ProviderRequestMutationService.cs`, `CommercialServiceBookingHandler.Handle(PublishCommercialServiceSlot)` | UT `ProviderRequestHandlerTests.cs` (+): multi-day accept rejected when day 2 full (regression for existing gap); window too short; channel lost after request; publish below holds → 409. IT `ServiceProviderRequestSqlServerTests.cs` (+): two concurrent accepts on last unit → exactly one wins | B7, B8, B10 |
| B8 | Notifications/audit text for new statuses | `ProviderRequestEvents` | UT: body per status, Vietnamese, no PII | SB-14 |

Slice B execution notes (08/12/2026):
- B1: the TM-225 migration (`20261114_tm225_service_request_lifecycle.sql`) is edited so that a rerun keeps the TM-231
  status list and accepts `AwaitingPayment`/`PaymentExpired` rows (`apply-schema.sh` reruns every migration). Decision
  by the developer 08/12/2026. **The next Azure `db-migrate` run needs `REAPPLY_CHANGED=20261114_tm225_service_request_lifecycle.sql`.**
  `tripmate_schema_v7.sql` is not changed (recent migrations are not folded into it).
- B1: both deposit CHECKs use `deposit_percent IS NOT NULL AND ...`: a NULL percent made the CHECK UNKNOWN, which SQL Server accepts.
- B2/B3 already map their new columns in `CommercialServiceConfiguration`/`ServiceBookingConfiguration` (otherwise the
  branch breaks at runtime between tasks); `Services` now declares `TR_Services_SetLastUpdatedAt` so EF does not use `OUTPUT`.
- B3: a prepaid booking whose amount due online is 0 is confirmed directly on accept (nothing to pay). The commission-base
  test for a prepaid `Completed` booking moves to slice C, where a prepaid booking can first become `Confirmed`.
- B4: `ServicePaymentAttempt` and `ServiceOffer` are mapped with properties only; their behaviour is written test-first in slices C and E.
  `ServiceBooking.OfferId` has no EF relationship yet (avoids a booking/offer insert cycle until slice E designs it).
- B6: hotel stay times are normalized before the availability lock and the duplicate check, so every request for one
  Vietnam check-in date uses one lock. The idempotency hash still covers the raw body. `ListBookableServiceOptions` still
  leaves hotels out (travelers find them through Explore/Nearby); not changed here.
- B6: two existing SQL tests relied on one traveler holding two active requests for the same start; they now use a
  second traveler / the next day, keeping their original intent (concurrency, itinerary history).
- B7: accept tests live in `ProviderRequestAcceptTests.cs`. The "publish below holds" case is a regression test that
  was already green from B6 (`CountHeldAsync`). `PaymentWindowTooShort` uses the §12 name (§8 listed `PaymentWindowClosed`).
- B8: the notification fallback no longer says "completed" for an unknown status.
- B5b (added 09/12/2026, it was missed in the first B6–B8 commit): the channel that decides `bookingMode` is the one of
  the provider linked to the POI (`ProviderPoiLinks`, unique per POI), the same rule as submit (`HasReadyChannelAsync`).
  It is evaluated only for the returned page. A service with an online policy and no POI link is `ContactOnly`.

### Slice C — Payment (PR 3)

| # | Task | Files | Tests | Edge |
|---|---|---|---|---|
| C0 | **Verify** payOS minimum amount and description limit; confirm `IPaymentGateway`/payOS gateway can query an order by code (needed for C3/C15). Record result in spec §12 | — | — | C3, C14, C15 |
| C1 | Domain `ServicePaymentAttempt` (namespace 7e15, `IsServiceOrderCode`, Creating/Pending/Success/Cancelled/Expired, snapshot fields) | `src/TripMate.Domain/Entities/ServicePaymentAttempt.cs` | UT `ServicePaymentAttemptTests.cs`: namespace bounds & < 2^53; no overlap with commission/tour codes; transition guards | C4, C5 |
| C2 | Provider payment channel: allow `ServiceProvider` as owner in channel submit/verify/get handlers (role check widened to owner role set), new `/provider/payment-channel` routes; Staff approve unchanged | `Features/Operator/PaymentChannels/**`, new `ProviderPaymentChannelController.cs` | UT: SP can submit own; TO flow unchanged (existing tests green); SP cannot read TO channel | P2 |
| C3 | Create/reuse payment link (lock, reconcile `Creating`, reuse valid, cancel+replace expired, `expiresAt=min(15m,deadline)`) | `Features/CommercialServices/Payments/CreateServicePaymentLinkCommand.cs` | UT `CreateServicePaymentLinkTests.cs`: wrong traveler 404; status ≠ AwaitingPayment 409; deadline passed 409; channel not Ready 409; reuse returns same URL; expired attempt replaced & remote cancel called; gateway throws → attempt Creating, next call reconciles; concurrent calls → one remote order | C1–C4, C14 |
| C4 | `ServicePaymentCompletion` (shared by webhook, mock, sync): C8–C12 | `Features/CommercialServices/Payments/ServicePaymentCompletion.cs` | UT `ServicePaymentCompletionTests.cs`: paid Full/Deposit statuses & amounts; replay no-op (1 notification); late paid ≤ deadline + capacity free → Confirmed; late > deadline → Cancelled+refund; capacity taken → refund; cancelled booking → refund; duplicate second payment → refund += amount | C7–C12 |
| C5 | Webhook routing: service namespace on channel route → C4 after signature/amount/currency/linkId/code/channel checks with **attempt snapshot key**; on platform route → reject+audit | `Traveler/Payments/Webhook/ProcessOperatorPayOsWebhookCommand.cs`, `ProcessPayOsWebhookCommand.cs` | UT + IT `DirectPayment/ServicePaymentWebhookTests.cs`: each rejection audited & no state change; rotated credentials still verify; tour & commission webhooks unchanged (existing suites) | C5, C6, C7 |
| C6 | Mock complete + sync endpoints; traveler detail endpoint with payment fields | `Payments/MockCompleteServicePaymentCommand.cs`, `SyncServicePaymentCommand.cs`, `CommercialServiceBookingController.cs` | UT: mock disabled when provider ≠ Mock → 404; sync uses gateway status only. IT: full happy path Hotel Full + Restaurant Deposit with Mock | C13, C15 |
| C7 | Lifecycle job: `AwaitingPayment` → `PaymentExpired` (+ cancel attempt), keep 100-row batches | `ServiceRequestLifecycleProcessor.cs` | UT `ServiceBookingLifecycleTests.cs` (+): expiry exactly at deadline; webhook-vs-job race resolved by lock (IT SQL) | C12 |

Slice C execution notes (09/12/2026):
- C0: findings are in spec §12 (payOS docs: order query exists; minimum amount and orderCode maximum not documented;
  `description` limit documented only for unlinked accounts). C14 stays at 25 characters (developer decision 09/12/2026).
- C1: a closed attempt (Expired/Cancelled) can still `Complete`, because a remote order can be paid after we closed it
  locally; the completion then decides confirm or refund (C9-C11). `Complete` returns false for a same-reference replay.
- C2: `PaymentChannelOwner` widens the owner gate to Service Providers (active provider login, as provider requests);
  the Tour Operator rules are unchanged. Routes: `/api/v1/provider/payment-channel` (GET/PUT, POST verify).
- C3: three steps so payOS is never called under a database lock. A `Creating` attempt younger than 2 minutes answers
  409 `PaymentLinkInProgress`; an older one is cancelled remotely (best effort) and closed before a new order. A closed
  attempt is saved before the new one is inserted (filtered unique index). Amount = floor(AmountDueOnline).
- C4: `ServicePaymentCompletion` is shared by webhook, mock-complete and sync; notices have their own Vietnamese text per
  outcome (the B8 texts would say "Bạn đã hủy" for a system cancel).
- C6: `IPaymentGateway.GetPaymentLinkStatusAsync` (default null) is implemented for the provider channel gateway only;
  "paid" = amountPaid >= amount, and `transactions` may be `{}` as in the payOS docs. The traveler list category filter
  now accepts Hotel (gap left by B6). `GET /api/v1/traveler/service-booking-requests/{id}` was added for C15.
- C7: no remote cancel at expiry: links are created with `expiredAt = min(15 min, deadline)`.

### Slice D — Cancellation & refund (PR 4)

| # | Task | Files | Tests | Edge |
|---|---|---|---|---|
| D1 | Domain `TryCancelByTraveler(now)` returning refund pct, `TryCancelByProvider(reason, now)`, `TryConfirmRefund(ref, now)` | `ServiceBooking.cs` | UT table: 48h exact → 100; 47:59:59 → 50; 24h exact → 50; 23:59:59 → 0; at start → reject; PayAtVenue → 0 / None; deposit base; floor rounding | D1–D3 |
| D2 | Traveler cancel endpoint extended; open attempt cancelled | `CommercialServiceBookingHandler` cancel path | UT + IT | D1, D2 |
| D3 | Provider cancel + refund confirmation endpoints (idempotency, ownership, audit) | `ServiceProviderRequests/*`, `ServiceProviderRequestsController.cs` | UT: reason 0/1/1000/1001 chars; same ref replay ok; different ref after Completed 409; foreign provider 404 | D3, D4 |
| D4 | Staff pending-refund list | `Features/Admin/ServiceRefunds/*`, admin controller | UT: Staff only; olderThanDays filter | D5 |
| D5 | Statement issuer ignores cancelled/refunded (assert existing guard) | `CommissionStatementService.cs` (read only unless gap found) | UT regression | D6 |

### Slice E — Offer from hotel inquiry (PR 5)

| # | Task | Files | Tests | Edge |
|---|---|---|---|---|
| E1 | Domain `ServiceOffer` (Open/Accepted/Expired/Withdrawn, `ValidFor=24h`) | `src/TripMate.Domain/Entities/ServiceOffer.cs` | UT transitions | E1, E5 |
| E2 | Create/withdraw offer (inquiry lock, withdraw previous, inquiry → Replied) | `CommercialServices/Stays/StayOfferHandler.cs`, `StayInquiriesController.cs` | UT: not owner 404; Declined inquiry 409; non-hotel / other-POI service 409; price 0/negative/decimal/over max; qty > capacity; past arrival; channel rules | E1, E2 |
| E3 | Accept offer → booking (SB-13, E3/E4), idempotent | `Stays/AcceptServiceOfferCommand.cs` | UT: replay same booking; withdrawn/accepted/expired 409; expires at exactly `ExpiresAt` → expired; service inactive; window too short → offer Expired; contact mapping email/phone | E3, E4 |
| E4 | Offer expiry in lifecycle job; inquiry detail shows offer | `ServiceRequestLifecycleProcessor.cs`, `StayInquiryHandler.cs` | UT | E5 |
| E5 | End-to-end IT: Contact → Offer → Accept → Mock pay → Confirmed → Outcome → statement base = offer price | IT `ServiceProviderRequests/Tm231AcceptanceTests.cs` | — | spec §9 #4 |

Slice D + E execution notes (09/12/2026). Developer decision: D and E are delivered together in one branch/PR
(`feature/tm231-cancel-refund-offer`, base `develop` `9c48661c`), no further slicing. Slice C (#303) merged as `9c48661c`.
- D1: `TryCancelByTraveler(now)`, `TryCancelByProvider(reason, now)`, `TryConfirmRefund(reference, now)`,
  `RefundPercentFor(now)`. The refund is `floor((AmountPaid − RefundAmount) · pct / 100)`: a duplicate payment already
  scheduled for refund (C11) is kept apart and not refunded twice; a refund already paid out (`Completed`) is reopened as
  `Pending` for the new total and the old transfer reference is cleared (the audit log keeps it).
- D2: a cancel of `AwaitingPayment`/`Confirmed` closes the open payment attempt locally (shared `ServicePaymentAttemptCloser`,
  also used by the expiry job) and notifies the provider. The remote payOS link is not cancelled: it expires by itself
  (≤ 15 min) and a payment that still arrives is recorded as a full refund (C10). The receipt carries `refundAmount` and
  `refundStatus`. A concurrent writer → `ServiceProviderRequest.VersionConflict` (409), never a 500 (B10).
- D3/D4: provider `POST …/{id}/cancel` and `POST …/{id}/refund-confirmation` reuse `ProviderRequestMutationService`
  (RowVersion + `Idempotency-Key`, like decision/outcome). **Schema:** the idempotency journal has a CHECK on
  `operation_type`, so `Cancel` and `Refund` need migration `20261209_tm231_service_operation_types.sql` (+ guarded
  rollback, 51233). The TM-225 migration declares the same four values so a `REAPPLY_CHANGED` of it keeps them.
  Confirming the same reference again (new key) is a silent success; another reference, or no pending refund → 409
  `ServiceBooking.RefundNotPending`. The pre-step that auto-completes an old booking is skipped for refund confirmation.
- D4 (Staff list): `GET /api/v1/admin/service-bookings/refunds?olderThanDays&pageNumber&pageSize`, Staff only, no traveler
  contact data. "Pending since" = the later of `CancelledAt` and the last successful payment attempt (a duplicate or a late
  payment opens a refund when the money arrives); fallback `PaidAt`, then `CreatedAt`. The provider list can now filter
  `AwaitingPayment`/`PaymentExpired`; the provider detail carries payment, cancellation and refund fields.
- D5: regression test only (`Status == Completed` guard of the statement is unchanged).
- **SB-11 / P7 gap found while writing the D5 test and fixed here:** a prepaid booking's `Completed` outcome used to demand
  an amount from the provider. `TryRecordOutcome` now bills a prepaid booking on `TotalPrice` (amount omitted, or equal to
  `TotalPrice`); pay-at-venue still needs the actual amount (the handler answers 400 when it is missing).
- E1: `ServiceOffer.Create/TryAccept/TryWithdraw/TryExpire/TryExpireNow`; `StayInquiry.TryMarkOffered()` (Sent → Replied).
  `ServiceBooking.CreateFromOffer` builds the booking already accepted by the offer's provider.
- E2: `POST /api/v1/provider/stay-inquiries/{id}/offers` body `{serviceId, quantity, totalPrice, note}`; dates come from the
  inquiry (check-in 14:00, check-out 12:00, Vietnam time). `POST /api/v1/provider/service-offers/{offerId}/withdraw`.
  Create, withdraw, accept and the expiry job all take `AcquireBookingAsync(inquiryId)`.
- E3: `POST /api/v1/traveler/service-offers/{offerId}/accept` (no `Idempotency-Key`: idempotent per offer, SB-13). An offer
  already accepted by the same traveler returns the booking it created (reading §12.5 E3 "replaying → same booking" with
  SB-13); a withdrawn/expired one → 409 `ServiceOffer.NotOpen` / `ServiceOffer.Expired`. An arrival that is no longer in the
  future, or a prepaid payment window under 30 minutes, expires the offer and answers 409 `ServiceOffer.Expired`.
- **Deviation (E1 vs B3):** `commercial.ServiceOffers` has no policy columns (spec §6), so the payment policy is snapshotted
  into the booking **when the offer is accepted**, not when it is created. Create validates the policy of that moment
  (Ready channel, amount ≥ 2,000 VND); accept re-validates it, so a policy change in between is honoured, never silent.
- E4: `StayInquiryView.Offer` (latest offer, effective status: an overdue open offer reads `Expired` before the job runs) on
  the traveler and provider detail and list; the job moves overdue `Open` offers to `Expired` (batch 100) and notifies the
  traveler.
- E5: `Tm231OfferAcceptanceSqlServerTests` runs Contact → Offer → Accept → Mock pay → Confirmed → Outcome → statement
  (`TotalActualAmount` 2,500,000, commission 250,000) on SQL Server through HTTP.

Retiring the deposit (10/12/2026, developer decision, added to the slice D + E branch): `UpdateServicePaymentPolicy` accepts only
`PayAtVenue` and `Full`; migration `20261210_tm231_retire_deposit_policy.sql` (forward-only, idempotent) moves services on `Deposit`
to `PayAtVenue`. Domain, CHECK constraints and snapshots are kept on purpose, so existing Deposit bookings still work.

## 3. Verification per slice (Definition of Done)

```powershell
dotnet build TripMate.slnx -c Release
dotnet test tests/TripMate.Application.UnitTests -c Release --no-build      # only the §0 known failure allowed
dotnet test tests/TripMate.Infrastructure.UnitTests -c Release --no-build
dotnet test tests/TripMate.Api.IntegrationTests -c Release --no-build --filter "FullyQualifiedName~CommercialServices|FullyQualifiedName~ServiceProviderRequests|FullyQualifiedName~DirectPayment|FullyQualifiedName~Payments"
$prFiles = @(git diff --name-only --diff-filter=ACMR origin/develop HEAD -- '*.cs'); dotnet format TripMate.slnx --verify-no-changes --no-restore --include $prFiles
```
Plus: every §12 edge id is listed against at least one passing test (traceability table filled in the PR description).

## 4. Edge-case → test traceability

| Spec §12 | Task(s) |
|---|---|
| N1–N5, N7 | A1–A3 |
| N6 | B5b (moved from A2, decision 08/12/2026) |
| B1 | B1 · B2 B2/B5 · B3 B3/B6 · B4 B3/B6 · B5 B6 · B6 B6 · B7 B6/B7 · B8 B3/B7 · B9 B5 + every endpoint auth test · B10 B7 IT |
| C1–C15 | C1–C7 (C0 verifies external limits) |
| D1–D6 | D1–D5 |
| E1–E5 | E1–E5 |

## 5. Risks & mitigations

| Risk | Mitigation |
|---|---|
| Widening channel handlers to Service Provider breaks tour payment | Keep TO paths byte-for-byte; existing DirectPayment UT/IT suites must stay green; new SP tests separate |
| Accept multi-day fix changes current behaviour | It is a bug fix (B7); covered by a regression test; mention in PR |
| payOS limits unverified | Task C0 before C3; constants single-sourced |
| Migration on UAT/prod | Script idempotent + rollback; applying it to a shared DB needs separate developer approval |
| Baseline flaky test | Documented in §0; not masked or skipped |

## 6. Out of plan (follow-up tasks)

Provider Web screens (FE), Traveler Mobile screens, Report 3 / Capstone_Docs update, applying the migration to UAT/prod.
