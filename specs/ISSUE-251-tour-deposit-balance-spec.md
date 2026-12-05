# ISSUE-251 Specification: Tour Package Deposit & Balance Settlement

- **Issue**: `FPTUCapstone/Capstone_BE#251`
- **Base branch**: `develop` (`Capstone_BE`, `Capstone_FE`, `Capstone_Mobile`)
- **Status**: Approved
- **Related PRs**: BE PR #209 (`20261126_add_tour_deposit_setup.sql`), FE PR #208

---

## 1. Scope & Non-Goals

### In Scope
1. Enforce **BR-154** (72-hour booking and payment cutoff before departure) consistently in quote, booking creation, and payment link creation.
2. Support **two-installment payment** (`Deposit` + `Balance`) for tours with `allow_deposit = true`, alongside full upfront payment (`Full`).
3. Add idempotent Database-First migration for `commerce.Bookings` and `payment.PaymentTransactions`.
4. Implement balance reminder and overdue auto-cancellation/deposit forfeiture background service.
5. Update all 6 downstream financial/reporting/ticketing subsystems to support multi-installment (`Deposit + Balance`) and forfeited-deposit bookings without data loss or miscalculation.
6. Expose additive DTO fields for FE (`Capstone_FE`) and Mobile (`Capstone_Mobile`).

### Out of Scope
- Modifying tour package deposit authoring (`allow_deposit`, `deposit_percent`, `balance_due_days_before_departure` — already live on `develop`).
- Supporting more than 2 installments or switching a `Full` booking to `Deposit` after creation.

---

## 2. Approved Business Rules

| ID | Rule | Specification |
|---|---|---|
| **D1** | **Payment Plan Choice** | When `Tour.AllowDeposit == true` and `now < BalanceDueAtUtc`, the Traveler may choose `PaymentPlan = Deposit` or `PaymentPlan = Full` at Quote and Create Booking. Default when omitted is `Full` (backward-compatible). |
| **D2** | **Deposit Calculation** | Calculated **after voucher discount** on `TotalAmount`: `depositAmount = Math.Round(totalAmount * depositPercent / 100m, 0, MidpointRounding.AwayFromZero)`, `balanceAmount = totalAmount - depositAmount`. If `totalAmount <= 0`, `depositAmount <= 0`, or `depositAmount >= totalAmount`, deposit is ineligible and `Full` payment is required. |
| **D3** | **Overdue Balance Forfeiture** | When `Status == DepositPaid && BalanceDueAtUtc <= now`, the background processor automatically cancels the booking (`Status = Cancelled`, `PaymentStatus = DepositForfeited`, `CancelReason = "BALANCE_PAYMENT_OVERDUE"`), expires any `Pending` balance payment link, releases `TourSchedule.ReservedCapacity`, creates **no** `Refund` or `DirectRefundCase` (deposit is forfeited), writes audit `BOOKING_BALANCE_OVERDUE_CANCELLED`, and notifies Traveler & Operator. Forfeited deposit counts as earned cancellation-fee revenue subject to platform commission / legacy settlement. |
| **D4** | **Past Balance Deadline & BR-154** | • `now >= StartAtUtc - 72h`: reject new bookings (`tour_booking.booking_cutoff_reached` / `MSG196`) and reject starting new payments (`PAYMENT_BOOKING_CUTOFF_REACHED` / `MSG169`, expiring `PendingPayment` holds and releasing slots).<br>• Past `BalanceDueAtUtc` but `> 72h` before departure: allow booking **only** with `PaymentPlan = Full` (100%); reject `Deposit` with `422 tour_booking.deposit_not_eligible`.<br>• Initial payment hold expiry: `PaymentExpiresAtUtc = min(now + TourBooking.PaymentExpiry, StartAtUtc - 72h)` (and `min(..., BalanceDueAtUtc)` when `PaymentPlan == Deposit`). |
| **D5** | **Ticket Issuance & Voluntary Cancellation While `DepositPaid`** | • E-ticket QR (`Booking.IssueTicket`) and `BookedTour` itinerary materialization occur **only** when transitioning to `Confirmed` + `Paid` (100% settled).<br>• Traveler voluntary cancellation while `DepositPaid`: applies BR-135 (`>14d: 100%`, `10–14d: 50%`, `<10d: 0%`) to **verified paid amount (`PaidAmount = DepositAmount`)**.<br>• Operator or Emergency cancellation while `DepositPaid`: refunds `100%` of `PaidAmount`. |

---

## 3. Database Schema (Database-First)

Migration: `database/migrations/20261202_add_booking_deposit_and_balance_payment.sql`

### `commerce.Bookings`
- `status` CHECK constraint expanded to include `'DepositPaid'`.
- `payment_status` CHECK constraint expanded to include `'DepositPaid'`, `'DepositForfeited'`.
- New columns:
  - `payment_plan VARCHAR(10) NOT NULL DEFAULT 'Full'` (`CHECK IN ('Full','Deposit')`)
  - `deposit_percent_snapshot DECIMAL(5,2) NULL`
  - `deposit_amount DECIMAL(12,2) NULL`
  - `balance_amount DECIMAL(12,2) NOT NULL DEFAULT 0`
  - `paid_amount DECIMAL(12,2) NOT NULL DEFAULT 0`
  - `balance_due_at DATETIME2 NULL` (UTC)
  - `balance_reminder_stage TINYINT NOT NULL DEFAULT 0` (`0`: none, `1`: 3-day reminder, `2`: 1-day reminder)
- Backfill: existing rows with `payment_status IN ('Paid','Refunded','PartiallyRefunded')` get `paid_amount = total_amount`.
- Index: `IX_Bookings_BalanceDueScan ON commerce.Bookings(status, balance_due_at) WHERE status = 'DepositPaid'`.

### `payment.PaymentTransactions`
- New column: `installment_type VARCHAR(10) NOT NULL DEFAULT 'Full'` (`CHECK IN ('Full','Deposit','Balance')`).
- Unique filtered index: `UX_PaymentTransactions_Booking_Installment_Success ON payment.PaymentTransactions(booking_id, installment_type) WHERE transaction_type = 'Payment' AND status = 'Success'`.

---

## 4. API Endpoints & Contracts (Additive)

- `POST /api/v1/traveler/tour-bookings/quote`
  - Optional request field: `paymentPlan?: "Full" | "Deposit"`
  - Additive response fields: `allowDeposit`, `depositEligible`, `depositIneligibleReason`, `depositPercent`, `balanceDueDaysBeforeDeparture`, `balanceDueAtUtc`, `selectedPaymentPlan`, `amountDueNow`, `depositAmount`, `balanceAmount`.
  - Error: `409 tour_booking.booking_cutoff_reached` (`MSG196`) when within 72h of departure.
- `POST /api/v1/traveler/tour-bookings`
  - Optional request field: `paymentPlan?: "Full" | "Deposit"` (included in idempotency fingerprint).
  - Additive response fields: `paymentPlan`, `amountDueNow`, `depositAmount`, `balanceAmount`, `paidAmount`, `balanceDueAtUtc`.
  - Errors: `409 tour_booking.booking_cutoff_reached`, `422 tour_booking.deposit_not_eligible`.
- `POST /api/v1/traveler/bookings/{bookingId}/payments`
  - Reused for both Step 1 (`Full` or `Deposit`) and Step 2 (`Balance` when `Status == DepositPaid`).
  - Additive response fields: `installmentType`, `balanceDueAtUtc`.
  - Errors: `409 PAYMENT_BOOKING_CUTOFF_REACHED` (`MSG169`), `409 PAYMENT_BALANCE_DEADLINE_PASSED`.
- `GET /api/v1/traveler/bookings/{bookingId}/payment`
  - Additive response fields: `paymentPlan`, `installmentType`, `depositAmount`, `balanceAmount`, `paidAmount`, `remainingAmount`, `balanceDueAtUtc`, `canPayBalance`.

---

## 5. Downstream Financial & Ticketing Consistency

1. **`BookingCancellationPaymentVerifier`**: aggregates all `Success` payment transactions (`SUM(Amount) == booking.PaidAmount`).
2. **`BookingCancellationRefundRules` & `CancelBookingCommandHandler` & `GetBookingCancellationPreviewQueryHandler` & `EmergencyRefundHandoff` & Complaints**: compute refunds from verified `PaidAmount`; allow cancelling `DepositPaid` bookings.
3. **`DirectCommissionStatementIssuer`**: sums all `Success` payment transactions per booking; includes `Cancelled` + `DepositForfeited` bookings as billable operator revenue.
4. **`OperatorRevenueAggregator`**: aggregates `SUM(Amount)` per `BookingId` (using `Max(PaidAt)`) instead of `.First()`; includes `DepositForfeited`.
5. **`DailyPayoutEligibilityReader`**: sums all `Success` payment transactions per booking; includes `DepositForfeited` in Cancellation fee settlement (90% TO / 10% platform).
6. **Tickets & Trip History**: `Booking.IssueTicket` and `GetTravelerTicketQueryHandler` remain gated on `Confirmed` + `Paid`; `TripHistoryClassifier` maps `DepositPaid` to `Upcoming` tab.
