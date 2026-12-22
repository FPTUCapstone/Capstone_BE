/* TM-253 service terms (D1, specs/TM-253-service-terms-and-deadlines-spec.md):
   a restaurant price is a budget estimate settled on the bill, so restaurant services are paid at the venue only.
   Data only, no schema change. Idempotent: a second run finds no row to change.
   Safe before or after the application deploy: every release reads PayAtVenue, and bookings already made keep the
   payment policy snapshotted on commercial.ServiceBookings. Not reversed by a rollback script: the previous value is
   printed below for the record. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;

SELECT service_id, name, payment_policy, deposit_percent
FROM commercial.Services
WHERE service_category = N'Restaurant'
  AND payment_policy <> N'PayAtVenue';

UPDATE commercial.Services
SET payment_policy = N'PayAtVenue',
    deposit_percent = NULL
WHERE service_category = N'Restaurant'
  AND payment_policy <> N'PayAtVenue';

PRINT CONCAT(N'Restaurant services switched to PayAtVenue: ', @@ROWCOUNT);

COMMIT TRANSACTION;
