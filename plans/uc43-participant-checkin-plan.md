# UC-43 participant checkin plan

Base: `feature/linhnv-booking-participant-checkin` off `develop` at `7af4c93a`. Spec: `specs/uc43-participant-checkin-spec.md`.

1. Idempotent, transaction-wrapped SQL migration `commerce.BookingParticipantCheckIns` (`SET XACT_ABORT ON`,
   `THROW` if `commerce.BookingParticipants`/`Bookings`/`Tickets` are missing, `IF OBJECT_ID(...) IS NULL` guard
   around `CREATE TABLE`, FKs to BookingParticipants/Bookings/Tickets/Users, unique on `booking_participant_id`,
   index on `booking_id`) plus matching `rollback/` script, re-confirming exact schema/column names against the
   real EF configurations before writing it — following the header/guard convention of the most recent file in
   `database/migrations/`.
2. Add failing focused unit tests first (TDD): mark-before-scan is rejected, mark-after-scan inserts, duplicate
   mark is idempotent (no second row), unmark deletes, wrong-operator is forbidden, scan response includes the
   initial (all-false) checklist, and the three progress call sites below each count actual presence rows.
3. Add the `BookingParticipantCheckIn` domain entity + EF configuration/DbSet, mirroring existing entity/config
   conventions (e.g. `Ticket.cs`/`TicketConfiguration`). No EF auto-migration — schema comes only from step 1's SQL.
4. Implement `MarkParticipantPresenceCommand`/Handler (reuse `CheckInTravelerCommandHandler`'s operator-ownership
   check; require `Ticket.Status == Used`; insert/delete `BookingParticipantCheckIn` row; catch unique-constraint
   races as idempotent success) and wire `POST /api/v1/operator/check-in/participants/{bookingParticipantId}/presence`.
5. Extend `CheckInModels.cs` with `ParticipantPresenceDto` and a 7th `Participants` field on `CheckInResultDto`;
   update the one existing construction call site in `CheckInTravelerCommandHandler.cs` (~line 361) to populate
   it from `BookingParticipant` left-joined to `BookingParticipantCheckIns`. Add
   `GET /api/v1/operator/check-in/tickets/{ticketCode}/participants` returning the same checklist shape.
6. Extract the `checkedIn` aggregation (currently re-implemented identically in
   `CheckInTravelerCommandHandler.ComputeDepartureProgressAsync`, `GetDepartureCheckInProgressQueryHandler`, and
   `GetOperatorTodayDeparturesQueryHandler`) into one shared helper that counts `BookingParticipantCheckIns` rows
   per schedule instead of `Booking.Quantity` per `Used` ticket, and call it from all three. Update/add each
   handler's existing tests accordingly — this is the step most likely to touch tests outside the new feature's
   own test files, so re-run the full check-in/progress/departures suites specifically after this step.
7. Run `dotnet build` and the full Application/Infrastructure test suites locally; fix any break; confirm the
   red tests from step 2 are now green and no existing check-in/progress/departures test regressed.
8. Report status and ask: merge / open PR / keep branch / discard — no remote action without explicit approval.
