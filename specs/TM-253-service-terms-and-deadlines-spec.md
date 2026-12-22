# TM-253 · Service terms, cancellation table and response deadlines

Status: **approved by the project owner on 22/12/2026**: four decisions, plus a request to deliver the whole flow in one pass. Source: `TRIPMATE_SERVICE_FLOW_COMPLETION_PROPOSAL.md` in the workspace root.

## 1. Scope

Restaurant, hotel and vehicle service bookings (UC-31, UC-79/80). This change touches the Backend, Web and Mobile.

Out of scope:

- percentage deposits (retired on 10/12/2026);
- paid vehicle delivery;
- charging damage beyond the security deposit;
- hotel security for property (H20);
- photos in service records;
- VAT invoices.

## 2. Decisions

| # | Decision |
|---|---|
| D1 | Restaurants are paid at the venue only. A provider cannot pick `Full` for a restaurant. An idempotent data script turns existing restaurant services back to `PayAtVenue`. Bookings keep their own snapshotted policy. |
| D2 | Hotels and vehicles keep `PayAtVenue` or `Full`. Prepaid cancellation by the traveler keeps the 48 h / 24 h tiers (100 / 50 / 0 %). A provider cancellation refunds 100 %. |
| D3 | `cancellationPolicySummary` is a provider note ("Lưu ý từ đối tác"). It never states or changes the refund. Clients show the platform cancellation table instead. |
| D4 | `ResponseDeadlineUtc = min(submittedAt + 24 h, startAt − 30 min)`. A traveler can only submit a request that starts at least 1 hour from now. |

## 3. Behaviour

### 3.1 Response deadline (D4)

- `ServiceBooking.ResponseLeadBeforeStart = 30 min`.
- `ServiceBooking.MinimumRequestLead = 1 h`.
- The same deadline drives four things:
  - accept and reject (`CanRespond`);
  - traveler cancellation of a pending request;
  - the expiry job (`ServiceRequestLifecycleProcessor` also selects pending requests with `StartAtUtc − 30 min ≤ now`);
  - every response field (`ResponseDeadlineUtc` in the traveler and provider DTOs).
- A booking created already accepted is not bound by the response deadline. These are an accepted stay offer (`CreateFromOffer`) and an accepted provider suggestion. The provider agreed up front. The payment window rule (≥ 30 min) still applies to prepaid ones.
- Submitting a request that starts in less than 1 hour fails with `ServiceBooking.TooSoon` (HTTP 422). This applies after the hotel start is normalised to 14:00.
- The expiry notice no longer says "trong 24 giờ".

### 3.2 Restaurant payment (D1)

- `UpdateServicePaymentPolicy` with `Full` on a restaurant returns `InvalidInput` "Nhà hàng chỉ nhận thanh toán tại nhà hàng.". The domain keeps handling restaurant bookings that were already made with an online policy, and their lifecycle stays covered by the existing tests, so the rule sits at the only entry point where a provider picks a policy.
- Script `database/migrations/20261222_restaurant_pay_at_venue.sql`:
  - sets `payment_policy = 'PayAtVenue'` and `deposit_percent = NULL` for restaurant services that use another policy;
  - is idempotent, leaves the schema unchanged and is safe before or after the deploy.

### 3.3 Agreed terms on the booking (D3, P0 of the 17/12 review)

- `ServiceUse` gains `ServiceTerms? Terms` (default `null`). `PlanUse` writes it once, when the request is created. The three paths are a direct submission, an accepted suggestion and an accepted stay offer.
- `ServiceTerms` fields:
  - `SavedAt`, `ServiceName`;
  - `PriceAmount` (null for an offer, which only has a total), `PriceUnit`, `PriceIncludesTax`;
  - `LocationLabel`, `Instructions`, `Address`, `Latitude`, `Longitude`;
  - `SecurityPerUnit`, `ProviderNote`;
  - `PaymentPolicy`, `CancellationRule`, which is either `Tiered48h24h` (prepaid) or `FreeBeforeStart` (pay at venue).
- The traveler projection reads location, instructions, unit, security per unit and provider note from `Terms` when present.
  - It exposes `TermsSavedAtUtc` and `CancellationRule`. Both are null for a booking made before this release, which keeps reading the live service.
  - The provider contact stays live: an operational hotline, not a term.
- A submission may send `ExpectedPriceAmount` and `ExpectedPriceUnit`. When they differ from the service, the request fails with `ServiceBooking.PriceChanged` (409) "Giá dịch vụ đã thay đổi. Vui lòng tải lại.". Older clients that send neither are unaffected.
- Compatibility:
  - new code reads records without `Terms`;
  - the previous release reads records with `Terms`, because System.Text.Json skips unknown members;
  - a write by the previous release drops `Terms`, so that booking falls back to the legacy display.

### 3.4 Provider cancellation flag

- `ServiceBooking.CanCancelByProvider()` holds the guard of `TryCancelByProvider`, reason excluded. The guard requires:
  - a submitted request;
  - status `AwaitingPayment` or `Confirmed`;
  - no started use and no open issue.
- `ProviderRequestDetail.CanCancel` exposes it. The field is appended with a default, so stored idempotent responses still load.

### 3.5 Vehicle handover with a closed slot

`ServiceCapacity.CanHandOverAsync` ignores availability slots with `Quantity = 0` when it reads the fleet limit. A closed slot stops new bookings; it does not mean the vehicles are gone. When no open slot is found, the handover is still refused.

## 4. API changes (additive)

- `POST /api/v1/traveler/service-booking-requests`:
  - optional body fields `expectedPriceAmount` and `expectedPriceUnit`;
  - new errors `ServiceBooking.TooSoon` (422) and `ServiceBooking.PriceChanged` (409).
- Traveler booking item: `termsSavedAtUtc`, `cancellationRule`.
- Provider request detail: `canCancel`.
- `PUT …/payment-policy`: restaurants reject `Full`.

## 5. Acceptance

1. Submitted 08:00, start 12:00. The deadline is 11:30. The provider cannot accept at 11:30. The job expires the request at 11:30.
2. Submitted 08:00 for next week. The deadline is 08:00 the next day.
3. A start 59 minutes away is rejected with `TooSoon`. A start 61 minutes away is accepted.
4. A pay-at-venue stay offer starting in 20 minutes still becomes a booking.
5. A restaurant cannot be set to `Full`. The data script is idempotent.
6. The provider edits name, price, location, instructions, security and note after a booking. The traveler still sees the booking-time values. A pre-release booking shows the live values with a null `termsSavedAtUtc`.
7. `expectedPriceAmount` that differs from the service gives 409. A request without it is accepted.
8. `canCancel` is false after an early check-in or seating, or while an `unserved` report is open. It is true for a confirmed request that has not started.
9. Two vehicles: one is out, the current slot is closed and the pickup slot is open with 2. The next handover succeeds.
10. Old records still read. The previous record shape still reads new records.
