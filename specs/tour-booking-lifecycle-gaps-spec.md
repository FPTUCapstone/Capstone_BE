# Tour booking lifecycle gaps — spec

Date: 18/12/2026. Source review: tour booking lifecycle against Report 3 (Drive revision 26/11/2026).
Implementation requested directly by the project owner; the decisions in §3 are the implementer's and
are listed for owner confirmation.

## 1. Problems

| # | Problem | Requirement |
|---|---|---|
| 1 | Tour bookings never become `Completed`: ended trips stay "Upcoming", cannot be reviewed (UC-33), TM-247 review reminders never fire. | Report 3: "Tour Completion Service … sets a booking to Completed after the tour ends." |
| 2 | An approved draft version can move the date/time of a departure that already has sold seats; only the operator is notified. | Real-user protection (UC-36 is silent). |
| 3 | A Traveler cannot cancel some participants of a group booking. | BR-158, BR-139. |
| 4 | Minimum participants has no effect: no "guaranteed" signal, no reason to cancel for low enrolment, cancelled travellers are not pointed to another date. | Report 3 UC-66 notice ("link to book another departure"); BR-136. |
| 5 | Participant details (name typo, document) cannot be corrected after booking. | Real-user need. |
| 6 | Public pages show the operator's policy template while every booking is created with BR-135. | BR-135 (owner decision 11/11/2026). |

## 2. Behaviour

1. **Tour Completion Service** (`TourCompletion:*`, enabled by default, 15-minute sweep). An ended
   `Scheduled` departure becomes `Completed`; its `Confirmed` bookings become `Completed` with a
   `BOOKING_COMPLETED` audit. Cancelled / Expired / Interrupted bookings and Cancelled / EmergencyStopped
   departures are untouched. Final payout and check-in progress accept `Completed`. Migration
   `20261218_tour_completion_backfill.sql` completes the history once.
2. **Sold departure time lock.** Save, submit and approve of a draft version reject a change of
   `StartAtUtc`/`EndAtUtc` on a departure with `ReservedCapacity > 0`
   (409 `operator_tour.schedule_time_locked_by_sold_slots`). The meeting point may change; on approval
   every Traveler holding a seat receives `TourMeetingPointChanged`.
3. **Partial cancellation (BR-158).** `POST /api/v1/bookings/{id}/cancellation` accepts `participantIds`.
   Allowed for the booking's Traveler on a fully paid `Confirmed` booking, before departure, while at
   least one participant remains, never leaving children/infants without an adult, never for a
   participant already checked in. Each participant's share = PaidAmount × its booked list price ÷ the
   list price of every seat ever on the booking, floored to VND; BR-135 applies to that share. Seats
   return to the departure; the booking stays `Confirmed`/`Paid` and its ticket stays valid. A later full
   cancellation refunds only the remaining share. Refund creation, operator return share and
   idempotency follow the full-cancellation path. The preview accepts `participantIds` and returns the
   participant list, `scope`, `refundBaseAmount`, `refundPercent`. Trip history keeps the booking in its
   tab; the partial refund stays visible on the detail.
4. **Minimum participants.** Public departures expose `isDepartureGuaranteed` and
   `participantsNeededForGuarantee` (paid + deposit-paid participants vs `MinimumCapacity`). Operators
   get one `DepartureBelowMinimum` notice when an under-filled departure is ≤ 4 days away
   (`TourCompletion:LowEnrolmentLead`). New reason `NotEnoughParticipants` for cancellation before
   departure (100% refund, BR-136); TripMate never cancels automatically. The cancellation notice
   points the Traveler to another departure.
5. **Participant correction.** `GET /api/v1/bookings/{id}/participants`,
   `PUT /api/v1/bookings/{id}/participants/{participantId}` for the booking's Traveler, closed 24 hours
   before departure, after check-in, or when the booking is not active. The document number is
   protected (BR-33), returned masked and never written to the audit log; the operator is notified.
6. **Traveler cancellation after departure start** is refused (`booking.cancellation.window_closed`);
   problems during the trip go through post-trip complaints.

## 3. Decisions to confirm

- Lock the date/time of sold departures instead of asking each Traveler to accept a move.
- Partial cancellation only for fully paid bookings; not for deposit bookings, not by the operator.
- Participant correction closes 24 hours before departure.
- Low-enrolment warning 4 days before departure.
- An emergency cancellation of a booking that already had a partial refund goes to Administrator
  review (existing behaviour for any booking with a prior refund).

## 4. Data

- `commerce.BookingParticipants`: `list_price`, `cancelled_at`, `cancelled_paid_share`,
  `cancellation_operation_id` (FK to `BookingCancellationOperations`), check constraints; legacy rows
  get `list_price` from the schedule's effective price. Additive and backward compatible.
- Local seed `database/seeds/20261218_seed_tour_lifecycle_local.sql` (guarded by
  `-v TRIPMATE_LOCAL_SEED=yes`): accounts `lc.*@tripmate.test`, shared test password, scenario data.

## 5. Out of scope

Moving a booking to another departure (needs price-difference rules); partial cancellation of deposit
bookings; invoice lines for cancelled participants.
