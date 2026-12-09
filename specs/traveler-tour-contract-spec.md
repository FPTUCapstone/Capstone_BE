# Traveler tour contract

Tour operators upload a PDF for a tour. A replacement creates a new version, and prior bookings retain access to the version they accepted. This feature uses the uploaded PDF directly.

## Booking

- Tours without an uploaded PDF use the existing booking flow.
- For a tour with a PDF, show the active PDF and the booking-specific details before confirmation. Details include the selected schedule, price, payment plan and applicable deposit, balance and due dates.
- Bind the acceptance to the authenticated traveler, the document version and the booking details. Reject stale acceptance if those details or version change.
- Persist acceptance with booking creation and capacity reservation in the existing serializable transaction. Request retries reuse the existing booking and acceptance.
- PayOS link creation follows successful booking creation. Balance payments reuse the acceptance for the original booking.
- The booking owner can retrieve the accepted PDF and the corresponding booking details. Existing bookings without an acceptance remain supported.

## Verification

Cover upload ownership, PDF version replacement, stale acceptance, booking retries, capacity contention and authorization on accepted downloads. Exercise full payment and deposits on web and mobile.
