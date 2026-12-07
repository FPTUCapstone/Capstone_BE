# UC-43: per-participant presence checklist after e-ticket scan

Status: draft for approval, 2026-12-07.
Base: `origin/develop` at `7af4c93a`. Branch: `feature/linhnv-booking-participant-checkin`.

## 1. Problem

A booking for N travelers (`Booking.Quantity = N`, N rows in `BookingParticipant`) gets exactly one `Ticket`
and one active `TicketQrCode` (`UX_Tickets_OneTicketPerBooking`, `UX_TicketQrCodes_OneActivePerTicket` — Decision
D2, 2026-10-24). `CheckInTravelerCommandHandler.CheckIn()` flips that single ticket `Valid → Used` on the first
scan and refuses any further scan of the same ticket (BR-85 / Decision D3, strict single-use). At the departure
gate, operators therefore have no record of *which* of the N travelers actually showed up — scanning once reports
the whole booking as boarded. `ComputeDepartureProgressAsync` (handler lines ~482-517) compounds this: it adds
the booking's full `Quantity` to `CheckedInParticipants` for every `Used` ticket, so the departure progress counter
also reflects registered headcount, not actual attendance.

User-confirmed scope (chosen option, "Quét 1 lần, rồi xác nhận số người"): the QR scan stays exactly as it is
today — one scan, one `Valid → Used` transition, no new QR codes, BR-85/D3 unchanged. After that scan, the
operator gets a checklist of the booking's named participants (from the existing `BookingParticipant` rows) and
ticks off who is physically present. The system must guarantee the ticked count can never exceed the booking's
registered participant count — which this design satisfies structurally, since there is exactly one checklist
row per existing `BookingParticipant` and each can be ticked at most once.

## 2. Goal and non-goals

Goal: after a ticket is scanned (`Used`), expose and let the operator maintain a per-`BookingParticipant`
presence flag, and make schedule-wide boarding progress reflect actual presence counts instead of raw `Quantity`.

Non-goals (kept out on purpose):
- No change to `Ticket`, `TicketQrCode`, or the scan endpoint's single-use semantics (BR-85/BR-86/D2/D3).
- No new QR code per participant (Option A, rejected — reverses D2).
- No bare numeric headcount without identity (Option B, rejected — doesn't answer "who").
- No change to `CheckInAuditJournal` admission semantics; presence toggles are a separate, idempotent write path
  with its own light concurrency guard, not routed through the audit journal.
- No change to `BookingParticipant` itself (no new column there) — presence is tracked in a new join table so a
  participant's identity data is never touched by check-in code.

## 3. Design

### 3.1 New table: `commerce.BookingParticipantCheckIns`

One row per `BookingParticipant` that has been marked present. Absence of a row = not yet marked.

Following the idempotent/guarded convention of the most recent migrations (e.g. `20261205_add_itinerary_boundary_legs_and_start_label.sql`: `SET XACT_ABORT ON`, explicit transaction, `THROW` if a prerequisite table is missing, `IF OBJECT_ID(...) IS NULL` guard before creating):

```sql
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'commerce.BookingParticipants', N'U') IS NULL
    THROW 51300, 'commerce.BookingParticipants must exist before applying the participant check-in migration.', 1;
IF OBJECT_ID(N'commerce.Bookings', N'U') IS NULL
    THROW 51301, 'commerce.Bookings must exist before applying the participant check-in migration.', 1;
IF OBJECT_ID(N'commerce.Tickets', N'U') IS NULL
    THROW 51302, 'commerce.Tickets must exist before applying the participant check-in migration.', 1;

IF OBJECT_ID(N'commerce.BookingParticipantCheckIns', N'U') IS NULL
BEGIN
    CREATE TABLE commerce.BookingParticipantCheckIns (
        id                      BIGINT IDENTITY PRIMARY KEY,
        booking_participant_id  BIGINT       NOT NULL
            CONSTRAINT FK_BookingParticipantCheckIns_BookingParticipants
            REFERENCES commerce.BookingParticipants(id),
        booking_id              BIGINT       NOT NULL
            CONSTRAINT FK_BookingParticipantCheckIns_Bookings
            REFERENCES commerce.Bookings(id),
        ticket_id               BIGINT       NOT NULL
            CONSTRAINT FK_BookingParticipantCheckIns_Tickets
            REFERENCES commerce.Tickets(id),
        checked_in_by_user_id   BIGINT       NOT NULL REFERENCES dbo.Users(id),
        checked_in_at_utc       DATETIMEOFFSET NOT NULL,
        CONSTRAINT UX_BookingParticipantCheckIns_OnePerParticipant
            UNIQUE (booking_participant_id)
    );

    CREATE INDEX IX_BookingParticipantCheckIns_BookingId
        ON commerce.BookingParticipantCheckIns (booking_id);
END

COMMIT TRANSACTION;
```

Exact column/schema names (`commerce.Bookings`, `commerce.Tickets`, `dbo.Users`, all lowercase `id`/`*_id`
columns) must be re-confirmed against the real `EntityConfiguration` files for each table at implementation time
— this spec assumes the same convention already seen in `OperatorProfileConfiguration`/`UserConfiguration`.

`booking_id`/`ticket_id` are denormalized onto the row (not just derivable through `booking_participant_id`) so
`ComputeDepartureProgressAsync` can aggregate by schedule/ticket without an extra join back through
`BookingParticipants`. The unique constraint on `booking_participant_id` is what structurally caps the ticked
count at the registered participant count — it is impossible to insert two presence rows for the same traveler.

Unmarking presence (operator un-ticks someone by mistake) deletes the row; no soft-delete, this is operational
state, not an audit trail. (The scan/ticket audit journal already exists for compliance-grade history.)

### 3.2 New command: mark/unmark a participant present

`POST /api/v1/operator/check-in/participants/{bookingParticipantId}/presence` — body `{ "present": bool }`.

Handler steps:
1. Load `BookingParticipant` by id, join its `Booking` → `Ticket`. 404 if not found.
2. Authorize: the ticket's schedule/tour must belong to the calling operator (reuse the same ownership check
   `CheckInTravelerCommandHandler` already uses — BR-84/BR-108).
3. Require `Ticket.Status == TicketStatus.Used`. If the ticket hasn't been scanned yet, return 409/`MSG-equivalent`
   ("scan the e-ticket before confirming individual travelers") — this enforces "scan first, checklist second."
4. `present = true`: insert a row (ignore if one already exists — idempotent). `present = false`: delete the row
   if present.
5. No serializable transaction/deadlock-retry loop here (unlike the scan handler) — this is a single-row
   insert/delete gated by a unique constraint, not a multi-step financial/ticket state transition; ordinary
   `SaveChangesAsync` with a catch for the unique-constraint race (two operators tapping the same row) returning
   success (idempotent) is sufficient.

### 3.3 Checklist read model

Extend `CheckInResultDto` (returned by `POST .../scan`) with the full participant checklist, so the operator's
app can render it immediately after the scan without a second round-trip:

```csharp
public sealed record ParticipantPresenceDto(
    long BookingParticipantId, string FullName, bool IsPresent);

public sealed record CheckInResultDto(
    string TicketCode, string BookingCode, string PassengerName, int ParticipantCount,
    DateTimeOffset CheckedInAtUtc, DepartureProgressDto Departure,
    IReadOnlyList<ParticipantPresenceDto> Participants);
```

`Participants` is populated from the booking's `BookingParticipant` rows left-joined against
`BookingParticipantCheckIns`, ordered by `BookingParticipant.Id` (same ordering `ResolvePassengerNameAsync`
already uses). A GET endpoint (`GET .../tickets/{ticketCode}/participants`) exposes the same shape for re-opening
the checklist later, since operators will revisit it after the initial scan.

### 3.4 Departure progress correction

The same `checkedIn` LINQ query — sum `Booking.Quantity` for every booking in the schedule whose `Ticket.Status
== Used` — is independently duplicated in **three** places today:
`CheckInTravelerCommandHandler.ComputeDepartureProgressAsync` (feeds the scan response's embedded
`DepartureProgressDto`), `GetDepartureCheckInProgressQueryHandler.Handle` (`GET .../progress`), and
`GetOperatorTodayDeparturesQueryHandler.Handle` (`GET .../departures`, per schedule in a loop). All three must
change together, or the GET endpoints keep showing inflated Quantity-based counts while only the scan response
is correct. Extract the corrected query into one shared static helper (e.g.
`CheckInProgressAggregation.CountCheckedInParticipantsAsync(dbContext, scheduleId, ct)` in
`Features/Operator/CheckIn/Common/`) that counts `BookingParticipantCheckIns` rows joined to `Bookings` on
`booking_id` filtered to the schedule, and call it from all three places instead of re-deriving it. `TotalEligibleParticipants`
(sum of `Quantity` across confirmed/paid bookings) and `WaitingParticipants` keep their existing definitions —
only the numerator changes, from "tickets scanned × quantity" to "participants actually ticked present."

## 4. Approaches considered

| Option | Verdict |
|---|---|
| A. One QR/ticket per participant | Rejected: reverses Decision D2, large blast radius on refunds/cancellation/ticket issuance. |
| B. Manual headcount number, no identity | Rejected: doesn't answer "who", can't catch a no-show by name. |
| C. Single scan + per-participant checklist, capped by the unique `BookingParticipant` row set (this spec) | Chosen: keeps BR-85/D3 untouched, smallest schema addition, structurally guarantees the cap the user asked for. |

## 5. Tests (TDD, written first)

| Test | Expectation |
|---|---|
| `MarkPresence_BeforeScan_ReturnsConflict` | Ticket still `Valid` → presence toggle rejected. |
| `MarkPresence_AfterScan_InsertsRow` | Ticket `Used` → insert succeeds, idempotent on repeat `present:true`. |
| `UnmarkPresence_DeletesRow` | `present:false` removes the row; repeat is a no-op. |
| `MarkPresence_WrongOperator_ReturnsForbidden` | Ownership check mirrors the scan handler's. |
| `MarkPresence_CannotExceedParticipantCount` | Attempting to insert a second row for the same `BookingParticipantId` is rejected by the unique constraint / handled idempotently — never creates a duplicate. |
| `DepartureProgress_CountsActualPresence_NotQuantity` | A schedule with one 10-person booking, ticket `Used`, 3 presence rows → `CheckedInParticipants == 3`, not 10, verified via all three call sites: scan response, `GET .../progress`, `GET .../departures`. |
| `ScanResponse_IncludesParticipantChecklist` | `POST scan` response's `Participants` lists all `BookingParticipant` rows with `IsPresent=false` initially. |

## 6. Acceptance

- New unit/integration tests pass; migration applies cleanly against a fresh DB and against the current `develop` schema.
- `dotnet build` clean; existing `CheckInTravelerCommandHandler`/progress tests still pass unchanged (scan/BR-85 behavior untouched).
- PR targets `develop`, describes this change only.

## 7. Risks

- Double-counting risk if `booking_id`/`ticket_id` denormalization ever drifts from `booking_participant_id`'s
  true parent — mitigated by writing all three in the same insert from the same loaded `BookingParticipant`
  aggregate, never passed in separately from the client.
- Operators could tick participants without reconciling against their physical ID remains a manual-trust step
  (same trust level as today's single scan) — out of scope to add ID verification here.
- Verified: every booking that can reach check-in is created via `Booking.Create(... participants ...)`
  (`CreateTourBookingCommandHandler.cs:200`, the only call site of `Booking.Create` in `src/`), which sets
  `Quantity = participants.Count`. So `BookingParticipant` row count always equals `Booking.Quantity` for any
  booking a ticket can belong to, confirming the unique-constraint cap is structurally sound and not just an
  assumption.
