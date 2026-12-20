# Service lifecycle hardening — Restaurant, stay and rental bookings

Source: `TRIPMATE_CLAUDE_SERVICE_PROMPT.md` and `TRIPMATE_CLAUDE_SERVICE_FOLLOWUP.md` (workspace), audit and UAT in `artifacts/tripmate-services/`.
Base: `origin/develop` `5c6c7d42`. Branch `feat/service-lifecycle-hardening`. No schema change: every new state lives in `commercial.ServiceBookings.fulfilment_json`.

## 1. Service record (all categories)

- **Restaurant**: seat (from start − 60 min, only if the table is free) → itemised bill → traveler agrees or disputes → Staff settles → Payment. No-show only after the 15-minute hold stored with the booking. Traveler can report "not seated" from the start.
- **Stay / rental**: early check-in on the arrival date; no-show after the first night's check-out time (stays) or the day after pick-up (rentals); check-out charges of a stay are itemised (surcharge, item, discount, damage); "not served" report.
- **Payment stage**: agreeing an amount is not proof of payment. What is still owed after the agreed amount (restaurant bill less net prepaid, stay charges, approved extensions) waits in `Payment`: the traveler may report `paid`, only the provider's `collect` or Staff's `collected` (with evidence) records money; Staff `unpaid` records the amount as outstanding. Prepaid money above a bill becomes exactly one refund obligation in the existing refund workflow.
- **Commission (UC-63, 10 %)**: on service revenue only — the service price of a stay/rental (including approved changes) or the bill's items less the provider's discounts, capped at the final bill; never on surcharges, damage, refunds or outstanding money.
- **No-show contest**: the traveler contests once within 7 days; Staff upholds or overturns (overturn = cancelled by the provider, full refund).
- **Overdue records**: one reminder a day after the service ended, Staff 48 hours later (`Issue = Overdue`); silence is never taken as payment.

## 2. Capacity (one rule everywhere)

`ServiceCapacity`: a published slot is the capacity in force until the next slot; at every instant of `[start, OccupiedUntil)` held units plus the request must fit. Used by the traveler calendar, submit, accept, payment reinstatement, suggested time, change requests and early seating, under a service-wide app lock taken before slot locks. Hotel room types with a room count are checked night by night (check-out day excluded) when accepting an offer or a request, reinstating a payment and applying a change.

For vehicles, also respect the [TM-253 pickup limits](TM-253-vehicle-overlap-spec.md) of all active rental segments, including the requested rental. A later increase in fleet size cannot override an earlier active pickup limit. When reducing a pickup slot, check peak use until the last segment tied to that pickup ends. Returns at the same instant as a new pickup release capacity first. Legacy vehicle requests without a submission key still undergo the availability check at approval.

## 3. Change requests and suggested time

- `GET/POST /api/v1/{traveler|provider}/service-ops/{id}/changes`, `POST …/changes/{changeId}` (`accept`, `reject`, `withdraw`). One open proposal at a time, valid 24 h and never past the current start (or end for an extension); nothing is held while it is open; capacity is checked when proposing and again, with the booking excluded, when accepting. Before the start any change (time, end, count, service); once in use only an extension. Prices: the booking's own unit price for the same service, the list price for another one, or the provider's quote. Prepaid money above the new price is refunded (traveler reducing the count: notice tier on the removed part; otherwise in full); a higher price is paid at the venue, never charged online.
- Suggested time with a rejection (`suggestedStartsAt`): accepted by the traveler at the price shown (`expectedAmount`), creating a new booking already accepted by the provider; valid 24 h and closes 30 min before the suggested start.

## 4. Outcome timing

`OutcomeAvailableAtUtc`, `AutoCompleteAtUtc` and the lifecycle cutoff use the end date (legacy bookings without a record). See also `specs/TM-253-outcome-timing-spec.md` for the provider-facing windows.

## 5. Compatibility and rollout

No migration. Records written before this release read with defaults for every new field, and the previous application reads records written by this one (`ServiceRecordCompatibilityTests`), so the release and an application rollback need no database coordination.

## 6. Product decisions applied (FOLLOWUP §5, approved 19/12/2026)

120-minute default, 15-minute hold, early seating up to 60 minutes if a table is free; no-show money only by the accepted terms with a Staff path; replacement offers valid up to 24 h and re-confirmed when the price changes; commission only on service revenue; early return/check-out by the stored policy with a review path (complaint). Deposit stays retired (R02/H02 N/A); stay security deposit is out of scope (H20 N/A).
