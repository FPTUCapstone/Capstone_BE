# TM-231 — Unified Service Booking: Request-to-Book, Offer, Payment & Nearby Services

Status: **APPROVED 08/12/2026** by Mai Nguyễn Tiến Đạt (§1–§11 + P1–P10). §12 edge-case rules added on the same
instruction ("mọi edge case phải bao phủ và xử lý triệt để").
Jira: https://tripmate-capstone.atlassian.net/browse/TM-231
Base: `origin/develop` @ `e604554e`

## 1. Why / Change Request vs. SRS baseline

SRS Report 3 §3.6 models Commercial Service as *request only*: UC-31 creates a request, UC-79 the
provider confirms/rejects, UC-80 the provider records the actual amount, UC-81→83 the platform
bills 10% commission monthly. There is no online payment, and hotels are a separate *contact*
channel (`StayInquiry`, TM-77) that never becomes a booking.

This change (approved by the product owner on 08/12/2026) turns §3.6 into one complete flow:

| Baseline | After TM-231 |
|---|---|
| Hotel = contact only (`StayInquiry` → free-text reply) | Hotel can be booked like other services; a contact can turn into a **structured Offer** that the traveler accepts |
| No payment; provider types `actual_amount` | Traveler pays **online into the provider's own payOS channel** (Full or Deposit), or pays at the venue (legacy) |
| Commission base = provider-entered `actual_amount` | Commission base = **server-fixed agreed price** for prepaid bookings |
| No cancellation/refund rules for services | Traveler/provider cancellation with a refund policy and a provider-side refund confirmation |
| Browse by category/search | Plus **nearby services** around a coordinate (GPS or the itinerary's night location) |

UC/BR impact (Report 3 needs a follow-up docs PR after this spec is approved):
UC-30, UC-31, UC-78, UC-79, UC-80, UC-81 (base amount), BR-87→89, BR-193→200 (BR-198 base),
new rules SB-01→SB-14 below. Tour flows (UC-27/28/41/42/67) are **not changed**.

## 2. Approved decisions

| # | Decision | Source |
|---|---|---|
| D1 | Payment model **B + C**: money goes directly to the provider's payOS channel. Per-service payment policy `Full` / `Deposit{percent}`. Platform keeps 10% via the existing monthly statement (UC-81→83). | Product owner 08/12 |
| D2 | Hotel, Restaurant and Vehicle share one lifecycle. | Product owner 08/12 |
| D3 | Confirmation mode = **Request-to-Book, approve-then-pay**: the provider accepts first, then the traveler pays. With the money going straight to the provider, this avoids refunds when a provider rejects. | Product owner 08/12 + this spec |
| D4 | A hotel contact (`StayInquiry`) can be answered with an **Offer** that converts into the same booking. | Product owner 08/12 |

## 3. Proposed defaults — confirm at spec approval

These are *not* in any source document. They are proposed defaults, implemented as named
constants so they are easy to change. Approving this spec approves them, unless marked otherwise.

| # | Default | Rationale |
|---|---|---|
| P1 | A third policy, `PayAtVenue` (0% online), exists. **All existing services migrate to `PayAtVenue`**, so the current flow and demo data keep working. Accept → `Confirmed` directly. | Backward compatibility; providers without payOS can still operate. |
| P2 | `Full`/`Deposit` require the provider's payment channel to be `Ready` (Staff-approved). Otherwise the service is shown as "Liên hệ" and cannot be requested. | Same rule as tour direct payment. |
| P3 | Deposit percent ∈ [10, 90], integer. Deposit amount = `floor(total * pct / 100)` in VND. The remainder is paid at the venue. | |
| P4 | Payment window after acceptance: `paymentDeadline = min(acceptedAt + 24h, startAt)`. Each payOS link lives 15 minutes (like BR-68) and can be re-created until the deadline. | |
| P5 | Traveler cancellation **after payment**: ≥48h before start → refund 100% of the paid amount; 24–48h → 50%; <24h → 0%. Provider cancellation after payment → 100%. | Simple, mirrors BR-135/BR-186. |
| P6 | Refunds are paid by the **provider** (the money is in their account). The booking holds `RefundStatus = Pending` until the provider confirms with a transfer reference. Staff can see pending refunds older than 3 days. | Same pattern as direct-operator refunds. |
| P7 | Commission base: prepaid `Completed` → `TotalPrice`. `PayAtVenue` `Completed` → `ActualAmount` (legacy). `NoShow` → 0 (BR-198 unchanged). | |
| P8 | Hotel inventory is **not** tracked as slots: the provider checks rooms when deciding (Request-to-Book). Vehicle/Restaurant keep `ServiceAvailability`, and **`AwaitingPayment` bookings also hold capacity**. | Matches "khách sạn còn phải check phòng trống". |
| P9 | Offers are only for hotel inquiries (the only contact channel that exists). Offer validity is 24h. | YAGNI |
| P10 | Nearby radius defaults to 5 km, max 20 km. Coordinates are rounded to 3 decimals (~110 m) and never stored. | Privacy |

## 4. Lifecycle (single `commercial.ServiceBookings` row)

```
                 Traveler request (UC-31)                   Offer accepted (hotel contact)
                          │                                            │
                          ▼                                            │
                PendingConfirmation ──reject──► Rejected               │
                  │   │  └─24h no answer──► Expired                    │
                  │   └─traveler cancel──► Cancelled                   │
                accept                                                 │
                  ├── policy PayAtVenue ──────────────► Confirmed ◄────┤ (PayAtVenue)
                  ▼                                        ▲           │
           AwaitingPayment ◄───────────────────────────────┼───────────┘ (Full/Deposit)
              │   │  └─deadline passed──► PaymentExpired   │
              │   └─traveler cancel──► Cancelled           │
              └── payOS webhook verified (Paid / DepositPaid) ─┘
Confirmed ──traveler cancel (P5) / provider cancel (100%)──► Cancelled (+ RefundStatus Pending if money paid)
Confirmed ──outcome (UC-80) / auto after 3 days──► Completed | NoShow ──► monthly statement (UC-81)
```

New statuses: `AwaitingPayment`, `PaymentExpired`. Existing statuses keep their meaning.

## 5. Business rules (SB = Service Booking, numbered for this change)

- **SB-01** Only `Active` services of `Active` providers with an `Active` account (`!MustChangePassword`) can be requested. This reuses the existing `Services(null)` filter.
- **SB-02** Hotel requests need `StartsAt` (check-in, 14:00 VN) and `EndsAt` (check-out, 12:00 VN). Nights = billing units of `PerNight`, from 1 to 30.
- **SB-03** Price is always computed on the server: `unitPrice * quantity * billingUnits`. The amount is frozen into `TotalPrice` at request or offer time. The client never sends an amount.
- **SB-04** `PaymentPolicy`, `DepositPercent` and the frozen `AmountDueOnline` are copied to the booking at creation. Later edits to the service do not affect existing bookings.
- **SB-05** Accept (UC-79) re-checks capacity for Vehicle/Restaurant, counting `Confirmed + AwaitingPayment`. For `Full`/`Deposit` it also re-checks that the provider channel is `Ready`.
- **SB-06** Only the booking's traveler can create a payment link, and only while `AwaitingPayment` and `now < PaymentDeadline`. One open attempt is reused (idempotent per booking).
- **SB-07** The payment is final **only** after a payOS webhook verified with the provider channel's checksum key, plus matching amount, currency and `paymentLinkId` (BR-73). The return URL is never authoritative.
- **SB-08** A webhook that arrives after `PaymentExpired`/`Cancelled` is recorded. The booking becomes `Cancelled` with `RefundStatus = Pending` for 100%, so the provider refunds it (same idea as the tour late-payment refund).
- **SB-09** Traveler cancellation follows P5. Provider cancellation of a paid booking needs a reason (≤1000 chars) and refunds 100%.
- **SB-10** Refund confirmation is provider-only: `RefundStatus Pending → Completed` with a transfer reference (≤100 chars), written to the audit log.
- **SB-11** Outcome (UC-80) for prepaid bookings only chooses `Completed`/`NoShow`. Amount = `TotalPrice` (P7). The existing `PayAtVenue` behavior is unchanged.
- **SB-12** Offer: only a provider who owns the inquiry's POI can create it, while the inquiry is `Sent`/`Replied`. The service must be a Hotel service linked to that POI. At most one `Open` offer per inquiry (a new one withdraws the old one).
- **SB-13** Accepting an offer creates the booking directly in `AwaitingPayment` (or `Confirmed` for `PayAtVenue`), with `RespondedByUserId = offer.ProviderUserId`. It is idempotent per offer.
- **SB-14** Every transition writes an `AuditLog` row and an in-app `Notification` to the other party (reusing `ProviderRequestEvents`). Notification bodies are in Vietnamese, as today.

## 6. Database (one idempotent script `database/migrations/20261208_tm231_unified_service_booking.sql` + rollback)

`commercial.Services` (add):
- `payment_policy NVARCHAR(20) NOT NULL DEFAULT N'PayAtVenue'`, CHECK IN (`PayAtVenue`,`Full`,`Deposit`)
- `deposit_percent TINYINT NULL`, CHECK `(policy='Deposit' AND pct BETWEEN 10 AND 90) OR (policy<>'Deposit' AND pct IS NULL)`

`commercial.ServiceBookings` (add + widen the status CHECK with `AwaitingPayment`, `PaymentExpired`):
- `payment_policy NVARCHAR(20) NOT NULL DEFAULT N'PayAtVenue'`, `deposit_percent TINYINT NULL`
- `amount_due_online DECIMAL(12,2) NOT NULL DEFAULT 0`, `amount_paid DECIMAL(12,2) NOT NULL DEFAULT 0`
- `payment_status NVARCHAR(20) NOT NULL DEFAULT N'Unpaid'`: `Unpaid|DepositPaid|Paid`
- `payment_deadline DATETIME2 NULL`, `paid_at DATETIME2 NULL`
- `cancelled_by NVARCHAR(20) NULL` (`Traveler|Provider|System`), `cancellation_reason NVARCHAR(1000) NULL`, `cancelled_at DATETIME2 NULL`
- `refund_status NVARCHAR(20) NOT NULL DEFAULT N'None'` (`None|Pending|Completed`), `refund_amount DECIMAL(12,2) NOT NULL DEFAULT 0`, `refund_reference NVARCHAR(100) NULL`, `refunded_at DATETIME2 NULL`
- `offer_id BIGINT NULL` FK → `commercial.ServiceOffers`

New `commercial.ServicePaymentAttempts` (modeled on `CommissionPaymentAttempts`):
`attempt_id, service_booking_id FK, order_code BIGINT UNIQUE` (namespace `7_000_000_000_000_000`, distinct from commission `8…` and tour codes), `gateway, amount_vnd, status (Creating|Pending|Success|Cancelled|Expired), payment_link_id, checkout_url, gateway_reference, channel_id FK → payment.OperatorPaymentChannels, channel_version, checksum_key_ref (encrypted snapshot), created_at, updated_at, expires_at, row_version`.

New `commercial.ServiceOffers`:
`offer_id, stay_inquiry_id FK, service_id FK, provider_user_id FK, start_datetime, end_datetime, quantity, total_price, note NVARCHAR(1000) NULL, status (Open|Accepted|Expired|Withdrawn), expires_at, service_booking_id NULL FK, created_at, row_version`. A filtered unique index allows one `Open` offer per inquiry.

Payment channel: reuse `payment.OperatorPaymentChannels` (owner column `tour_operator_user_id`, FK to `dbo.Users`). A Service Provider user owns at most one row (the existing unique index on owner user). **No schema change.**

## 7. API (all under `/api/v1`, Result + `HandleFailure`, `Idempotency-Key` header on writes)

Traveler (role `Traveler`):
| Method | Route | Notes |
|---|---|---|
| GET | `/commercial-services/nearby?lat&lng&radiusKm&category&page&pageSize` | Public (anonymous allowed). Sorted by distance asc, then id. Query names are exactly `lat` / `lng`. Returns `distanceKm`, `priceAmount`, `priceUnit`, POI name/coords (slice A); `bookingMode` (`Request`/`ContactOnly`), `paymentPolicy`, `depositPercent` are added in slice B (N6). |
| POST | `/traveler/service-booking-requests` | **Existing**: now also accepts Hotel (SB-02); response adds `paymentPolicy`, `amountDueOnline`. |
| GET | `/traveler/service-booking-requests[/{id}]` | Existing list; adds `{id}` detail with payment/refund fields. |
| POST | `/traveler/service-booking-requests/{id}/payment-link` | SB-06 → `{ checkoutUrl, amount, expiresAt, gateway }` |
| POST | `/traveler/service-booking-requests/{id}/payments/mock-complete` | Only when `Payment:Provider = Mock` (UAT/demo) |
| POST | `/traveler/service-booking-requests/{id}/cancel` | **Existing**: extended to `AwaitingPayment` and `Confirmed` (P5) → returns `refundAmount` |
| POST | `/traveler/service-offers/{offerId}/accept` | SB-13 |
| GET | `/traveler/stay-inquiries/{id}` | **Existing**: adds `offer` (open/latest) |

Service Provider (role `ServiceProvider`):
| Method | Route | Notes |
|---|---|---|
| GET/PUT | `/provider/commercial-services/{id}/payment-policy` | Set `PayAtVenue`/`Full`/`Deposit{pct}`; `Full`/`Deposit` need channel `Ready` |
| GET/POST | `/provider/payment-channel`, `/provider/payment-channel/verify` | Reuse the operator channel handlers with the owner = current provider user; Staff approval reuses the existing admin screen |
| POST | `/provider/service-booking-requests/{id}/decision` | **Existing**: `Confirmed` now leads to `AwaitingPayment` when the policy needs payment |
| POST | `/provider/service-booking-requests/{id}/cancel` | SB-09 (paid → refund 100%) |
| POST | `/provider/service-booking-requests/{id}/refund-confirmation` | SB-10 |
| POST | `/provider/stay-inquiries/{id}/offers` | SB-12 |
| POST | `/provider/service-offers/{offerId}/withdraw` | |

Webhook: **existing** `POST /payments/payos/channel/{channelId}/webhook`. Order codes in the service
namespace are routed to a new `ServicePaymentCompletion` processor. Tour and commission handling is untouched.

Background: the existing `ServiceRequestLifecycleProcessor` adds `AwaitingPayment → PaymentExpired`
(and cancels the open attempt), and `ServiceOffer Open → Expired`.

## 8. Error codes (new, in `CommercialServiceErrorCodes`)

`ServiceBooking.PaymentNotRequired`, `ServiceBooking.PaymentWindowClosed`, `ServiceBooking.ChannelNotReady`,
`ServiceBooking.InvalidState`, `ServiceBooking.RefundNotPending`, `ServiceOffer.NotOpen`, `ServiceOffer.Expired`,
`ServiceOffer.ServiceMismatch`, `Nearby.InvalidCoordinates`. HTTP mapping follows the existing `ToStatus` conventions (400/403/404/409/422).

## 9. Acceptance criteria

1. Vehicle/Restaurant with `PayAtVenue`: the existing tests stay green, with no behavior change.
2. Hotel request → accept → `AwaitingPayment` → mock/webhook paid → `Confirmed` (`Paid`) → outcome `Completed` → commission statement uses `TotalPrice`.
3. ~~`Deposit 30%`~~ **Retired 10/12/2026** (see §12.6): `Full` is the only online policy. A `Full` booking's link amount is `floor(TotalPrice)` and its commission base is `TotalPrice`. A `Deposit` booking made before the change still finishes with `PaymentStatus = DepositPaid` and the same commission base.
4. Contact → Offer → Accept → pay → `Confirmed`, and the offer is `Accepted` with a link to the booking.
5. Deadline passes → `PaymentExpired`; capacity is released; a late webhook → `Cancelled` + `RefundStatus Pending` 100%.
6. Traveler cancels at 30h before start after paying 1,000,000 → refund 500,000 Pending → provider confirms → `Completed`.
7. Webhook with a wrong signature, amount, link id or channel → rejected and audited; booking unchanged; replaying a valid webhook is a no-op.
8. Nearby: invalid lat/lng → 400; results sorted by distance and limited by radius; services without a POI are excluded.
9. Ownership: a provider cannot act on another provider's booking, offer or inquiry (403/404 as today).
10. `dotnet build` Release + all test projects green; `dotnet format --verify-no-changes` on changed files.

## 10. Delivery slicing (each slice = one PR to `develop`)

1. **TM-231-A Nearby services** (independent, smallest).
2. **TM-231-B Schema + lifecycle + payment policy + hotel request + capacity hold.**
3. **TM-231-C Payment**: attempts, link, webhook routing, mock, expiry job, provider payment channel.
4. **TM-231-D Cancellation and refund confirmation.**
5. **TM-231-E Offer from hotel inquiry.**
6. Follow-ups (separate tasks): Provider Web screens (FE), Traveler Mobile screens, Report 3 / Capstone_Docs update.

## 11. Out of scope

Automatic payOS refunds/payouts, platform-held funds, multi-currency, partial-quantity cancellation,
offers for Restaurant/Vehicle, changes to the tour payment flow, and real-time hotel room inventory.

## 12. Edge-case rules (binding; each one has at least one test in `plans/TM-231-plan.md` §4)

Constants live on the owning entity/query (AGENTS §4.1): `MinimumPaymentWindow = 30 min`, `PaymentLinkLifetime = 15 min`,
`MinimumOnlineAmountVnd = 2_000` (payOS minimum — **NOT_VERIFIED** against payOS docs, verify in task C0),
`ServiceOrderNamespace = 7_000_000_000_000_000` (+1e12, stays below payOS max 2^53-1 = 9_007_199_254_740_991).

C0 result (09/12/2026, from <https://payos.vn/docs/api/> and <https://payos.vn/docs/cau-hoi-thuong-gap>):
- `GET /v2/payment-requests/{id}` exists; `{id}` is the merchant `orderCode` or the payOS `paymentLinkId`; headers
  `x-client-id` / `x-api-key`; data has `amount`, `amountPaid`, `amountRemaining`, `status`, `transactions`. Only `PENDING`
  and `CANCELLED` appear in the docs, so C3/C15 decide "paid" from `amountPaid >= amount`, not from the status text.
  `OperatorDirectPayOsGateway` has no query method yet; slice C adds one.
- Minimum amount: **not documented**. `MinimumOnlineAmountVnd = 2_000` stays **NOT_VERIFIED** until a link of 1,000 and
  2,000 VND is tried on a test channel.
- `orderCode` maximum: not documented; 2^53-1 stays an assumption (JSON number safety).
- `expiredAt`: Unix timestamp, Int32 (the gateways already send seconds).
- `description`: documented limit **9 characters for bank accounts not linked through payOS**; no limit is documented for
  linked accounts (25 is not documented). The tour flow already sends `TM {bookingCode}` (> 9). **Decision 09/12/2026
  (developer): keep C14 as written (≤ 25, `TM SB{id}`), the same as the tour flow.**

### 12.1 Nearby (slice A)
- N1 `lat` ∉ [-90, 90], `lng` ∉ [-180, 180], only one of them given, or a non-finite value → 400 `Nearby.InvalidCoordinates`.
- N2 `radiusKm` missing → 5; ≤ 0 or > 20 → 400. `category` outside `AllowedCategories` → 400. Page/pageSize use the existing Explore bounds.
- N3 Coordinates are rounded to 3 decimals **before** any use; raw values are never logged, persisted or echoed.
- N4 A bounding box (`LocationBounds`, latitude clamped, longitude handled across ±180) pre-filters, then the exact
  `GeoDistance` cut-off filters. Order: `distanceKm ASC, serviceId ASC` (stable paging).
- N5 Excluded: service without `PoiId`, POI not `Active`, provider/service/account not active, `MustChangePassword`, service `Unavailable`.
- N6 `bookingMode = ContactOnly` when the policy is `Full`/`Deposit` and the provider channel is not `Ready`; otherwise `Request`.
  **Delivered in slice B** (decision 08/12/2026): it needs the payment policy columns added by B1, so the slice A response
  has no `bookingMode`, `paymentPolicy` or `depositPercent`; slice B adds all three (plan task B5b).
- N7 No match → 200 with an empty page, never 404. Anonymous is allowed; the response has no traveler-specific data.

### 12.2 Request, policy and capacity (slice B)
- B1 The migration is idempotent (re-run = no-op) and has a rollback. Existing rows → `PayAtVenue`, `Unpaid`, `None`.
- B2 Policy update: `Deposit` needs an integer pct in [10, 90]; other policies need pct = null; `Full`/`Deposit` need channel `Ready` → else 409 `ChannelNotReady`.
- B3 Policy, pct, price and `AmountDueOnline` are **snapshotted at request/offer creation**. Later service edits never change an existing booking.
- B4 `AmountDueOnline`: `Full` = total, `Deposit` = floor(total·pct/100), `PayAtVenue` = 0. If 0 < due < `MinimumOnlineAmountVnd` → 422 `AmountTooSmall` at request time.
- B5 Hotel: check-in = VN date of `StartsAt` at 14:00, check-out = VN date of `EndsAt` at 12:00 (inputs are normalized; any offset accepted).
  Nights 1..30, `EndsAt` required, check-in date ≥ today (VN), and the check-in instant must still be in the future.
  `Quantity` (rooms) ≥ 1 and ≤ `Capacity` when set.
- B6 One active booking (`PendingConfirmation`/`AwaitingPayment`) per traveler + service + start → 409 `DuplicateActiveRequest`.
  The same `Idempotency-Key` + same body still replays the original response (existing behavior).
- B7 Capacity (Vehicle/Restaurant) counts `Confirmed + AwaitingPayment` on **every occupied day** (multi-day vehicle),
  at request, at accept and when the provider publishes a slot. Locks are taken in ascending day order (no deadlock).
  *This also fixes an existing gap: accept currently checks only the first day.*
- B8 Accept with a prepaid policy requires `min(now+24h, StartAt) − now ≥ MinimumPaymentWindow`, else 422 `PaymentWindowTooShort`,
  and re-checks channel `Ready`. `PayAtVenue` accept keeps the existing rule (start in the future).
- B9 Traveler or provider account inactive/locked/`MustChangePassword` → the actions of that actor are forbidden (existing gate on every new endpoint).
- B10 Concurrency: every booking mutation takes `AcquireBookingAsync` + RowVersion check inside `ExecuteInTransactionAsync`;
  a `DbUpdateConcurrencyException` → 409 `VersionConflict`, never a 500.

### 12.3 Payment (slice C)
- C1 Payment link only for the booking's traveler, status `AwaitingPayment`, `now < PaymentDeadline`, channel still `Ready`.
  Otherwise 403/404/409 (`InvalidState`, `PaymentWindowClosed`, `ChannelNotReady`).
- C2 At most one `Pending` attempt per booking (filtered unique index). A still-valid one is **reused** (same URL).
  An expired one is cancelled remotely (best effort) and replaced. Link `expiresAt = min(now + 15 min, PaymentDeadline)`.
- C3 Gateway failure/timeout leaves the attempt `Creating`. The next request reconciles it first (cancel the remote order by
  order code, then mark it `Cancelled`), so one booking never has two live remote orders.
- C4 The attempt stores the channel id, version and the **encrypted checksum key snapshot**. Rotating the provider's credentials
  after link creation does not break verification of that link.
- C5 Webhook routing: the service namespace on the channel route → service processor. The service namespace on the platform route
  → rejected + audited. Channel id ≠ attempt channel → rejected + audited (`OperatorChannelMismatch`).
- C6 Rejected and audited without a state change: invalid/missing signature, amount ≠ attempt amount, currency ≠ VND,
  `paymentLinkId` ≠ attempt, `code` ≠ "00".
- C7 Replaying a valid webhook → 200, no second transition, no second notification (idempotent on attempt `Success`).
- C8 Paid while `AwaitingPayment` → `Confirmed`; `PaymentStatus = Paid` (Full) / `DepositPaid` (Deposit); `AmountPaid`, `PaidAt` set; both parties notified.
- C9 Late payment (booking `PaymentExpired`): if the gateway-verified paid time ≤ `PaymentDeadline` **and** capacity is still free → reinstate
  to `Confirmed`. Otherwise `Cancelled` (`CancelledBy = System`) with `RefundStatus = Pending`, `RefundAmount = paid`.
- C10 Payment on a booking cancelled by the traveler/provider → full refund pending (as C9 second branch).
- C11 A second successful payment for an already-paid booking (race between two links) → attempt `Success`, booking unchanged
  except `RefundAmount += amount`, `RefundStatus = Pending`; the provider is notified to refund the duplicate.
- C12 Expiry job and webhook racing on the same booking are serialized by the booking lock; the loser re-reads and follows C8/C9.
- C13 `mock-complete` exists only when `Payment:Provider = Mock` **and** the attempt gateway is `Mock`; otherwise 404. It uses the same completion code as the webhook.
- C14 payOS `description` is ≤ 25 chars (`TM SB{id}`), and `items`/`buyerName` contain no PII beyond what payOS needs.
- C15 The return URL is never authoritative. `GET .../{id}` shows `AwaitingPayment` until a verified webhook or a server-side
  status check (`POST .../payments/sync`, gateway query by order code) confirms payment.

### 12.4 Cancellation and refund (slice D)
- D1 Traveler cancel: `PendingConfirmation` (existing rule), `AwaitingPayment` (no money; open attempt cancelled),
  `Confirmed` before `StartAt`. At or after `StartAt` → 409 `InvalidState`.
- D2 Refund tiers use server time vs `StartAt` with inclusive lower bounds: `≥ 48h` → 100%, `≥ 24h` → 50%, else 0%.
  `RefundAmount = floor(AmountPaid · pct / 100)`. `PayAtVenue` / unpaid → 0. A refund of 0 → `RefundStatus = None`.
- D3 Provider cancel: `AwaitingPayment` or `Confirmed` with no outcome yet. A reason of 1..1000 chars is required. A paid booking → refund 100% of `AmountPaid`.
- D4 Refund confirmation: provider-owned, `RefundStatus = Pending`, reference 1..100 chars. Replaying the same reference → success;
  a different reference after `Completed` → 409. Audited.
- D5 A Staff list of pending refunds (`GET /admin/service-bookings/refunds?olderThanDays=3`) gives visibility. No Staff write action.
- D6 Cancelled/refunded bookings never reach a commission statement (only `Completed` can be assigned — existing guard).

### 12.5 Offer (slice E)
- E1 Create: the provider owns the inquiry POI. The inquiry is `Sent`/`Replied` (not `Declined`). The service is a Hotel service of that POI
  and is active. Total price is an integer VND in (0, `MaximumAmount`]. Quantity is 1..`Capacity`. The inquiry arrival date is still bookable (B5).
  The policy rules of B2/B4 apply.
- E2 Creating a new offer withdraws the previous `Open` one in the same transaction (inquiry lock). The inquiry becomes `Replied`.
- E3 Accept: the traveler owns the inquiry, the offer is `Open`, `now < ExpiresAt`, the service is still active, the arrival is still in the future,
  and the payment window is ≥ `MinimumPaymentWindow` (else the offer → `Expired`, 409). The booking is created per SB-13.
  Replaying the same key → same booking. Accepting a `Withdrawn`/`Accepted`/`Expired` offer → 409 `ServiceOffer.NotOpen`.
- E4 The booking contact is copied from the inquiry: an email contact → `ContactEmail`, a phone contact → `ContactPhone`.
- E5 The offer expiry job moves `Open` → `Expired` after `ExpiresAt`, idempotently.

### 12.6 Refinements made while building slices D and E (09/12/2026, see plan "Slice D + E execution notes")
- D (schema): provider cancellation and refund confirmation are stored in `commercial.ServiceProviderRequestOperations`, whose
  `operation_type` has a CHECK; migration `20261209_tm231_service_operation_types.sql` widens it to `Decision`, `Outcome`,
  `Cancel`, `Refund` (rollback refuses with 51233 while such rows exist). No other schema change.
- D2: the refund base is the money paid **for the booking**: `AmountPaid − RefundAmount` (a duplicate payment already owed back
  by C11 is not refunded twice). The remote payOS link is not cancelled; a payment that still arrives becomes a full refund (C10).
- D5 "pending since": the later of `CancelledAt` and the last successful payment attempt (fallback `PaidAt`, `CreatedAt`).
- D3/D4 endpoints take `rowVersion` + `Idempotency-Key`, like decision and outcome.
- SB-11/P7: a prepaid booking's `Completed` outcome is billed on `TotalPrice`; the provider sends no amount (or the same
  amount). Pay-at-venue is unchanged.
- E1/B3: the offer table has no policy columns, so the payment policy is snapshotted into the booking at **accept**, after the
  same checks as at create (Ready channel, amount due ≥ 2,000 VND).
- **P3 retired (developer decision 10/12/2026):** the percentage deposit is removed from the product. A provider can only choose
  `PayAtVenue` or `Full` (`PUT …/payment-policy` answers 400 for `Deposit`); migration `20261210_tm231_retire_deposit_policy.sql`
  moves services still on `Deposit` back to `PayAtVenue`. The domain, the CHECK constraints and `depositPercent` (always null now)
  stay so a Deposit booking already made is still read and finished; nothing creates a new one. Sections of this spec that
  describe `Deposit` (P3, B2, B4, §6, C8, D2 deposit base) apply only to those existing bookings.
- E3: repeating the accept by the inquiry's traveler returns the booking created the first time (SB-13); only a withdrawn or
  expired offer answers 409. An arrival that has passed, or a prepaid payment window under 30 minutes, expires the offer.

### 12.7 Traveler side (11/12/2026)
- `GET /commercial-services/{id}` and `GET /commercial-services/poi/{poiId}/options` add `paymentPolicy` and `bookingMode` (N6 rule), so the
  traveler knows before sending a request that it is prepaid, or that it can only be arranged by contact.
- `GET /traveler/service-booking-requests[/{id}]` adds `canCancel`, `cancelRefundAmount` (what cancelling now would refund, D1/D2),
  `cancelledBy`, `cancellationReason` and `refundReference`. The cancel receipt stays authoritative.
- `remainingQuantity` of a slot now follows B7: it subtracts `Confirmed + AwaitingPayment` on every occupied day.
- No schema change.
