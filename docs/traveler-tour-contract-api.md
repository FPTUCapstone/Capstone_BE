# Traveler tour contract API

- The booking quote returns `contract: null` for tours without a PDF. Otherwise it returns `contract.versionId`, `contract.details` and `contract.acceptanceToken`. Display the details and the PDF before asking the traveler to accept.
- Preview PDF: GET /api/v1/traveler/tour-bookings/schedules/{scheduleId}/contract/{versionId}/pdf.
- Create the booking using POST /api/v1/traveler/tour-bookings with the existing Idempotency-Key header. Include `contractAcceptanceToken` from the current quote only after the traveler accepts. Keep that token and the same key on transport retries of the same request. On HTTP 409 with `tour_booking.contract_acceptance_required`, fetch a fresh quote and ask the traveler to accept it.
- Accepted details: GET /api/v1/traveler/bookings/{bookingId}/contract.
- Accepted PDF: GET /api/v1/traveler/bookings/{bookingId}/contract/pdf.
- Existing bookings without an acceptance return 404 for accepted details and PDF. Current payment endpoints handle initial and balance payments.
- Apply 20261208_add_traveler_tour_contracts.sql before deploying this backend. Its quote and create handlers read the version table even for tours with no PDF.

## Operator publication

GET and PUT /api/v1/operator/traveler-contract are scoped to the signed-in operator. PUT accepts a multipart PDF in the file field and publishes a new version for every tour owned by that operator. Apply 20261209_scope_traveler_contracts_to_operator.sql after the original migration. Legacy tour-specific versions remain readable through bookings that accepted them. They do not automatically become operator-wide publications.
