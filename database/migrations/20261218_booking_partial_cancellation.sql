-- BR-158 partial cancellation: a Traveler may cancel one or more participants of a group booking.
-- Each participant keeps the list price of its seat (share basis) and, once cancelled, the time,
-- the PaidAmount share it released and the cancellation operation that released it.
-- Idempotent.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH(N'commerce.BookingParticipants', N'list_price') IS NULL
    ALTER TABLE commerce.BookingParticipants ADD list_price DECIMAL(18,2) NULL;

IF COL_LENGTH(N'commerce.BookingParticipants', N'cancelled_at') IS NULL
    ALTER TABLE commerce.BookingParticipants ADD cancelled_at DATETIME2 NULL;

IF COL_LENGTH(N'commerce.BookingParticipants', N'cancelled_paid_share') IS NULL
    ALTER TABLE commerce.BookingParticipants ADD cancelled_paid_share DECIMAL(18,2) NULL;

IF COL_LENGTH(N'commerce.BookingParticipants', N'cancellation_operation_id') IS NULL
    ALTER TABLE commerce.BookingParticipants ADD cancellation_operation_id BIGINT NULL;

COMMIT TRANSACTION;
GO

SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE name = N'FK_BookingParticipants_CancellationOperation')
    ALTER TABLE commerce.BookingParticipants WITH CHECK
        ADD CONSTRAINT FK_BookingParticipants_CancellationOperation
        FOREIGN KEY (cancellation_operation_id)
        REFERENCES commerce.BookingCancellationOperations(operation_id);

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_BookingParticipants_Cancellation')
    EXEC(N'ALTER TABLE commerce.BookingParticipants WITH CHECK
        ADD CONSTRAINT CK_BookingParticipants_Cancellation CHECK (
            (cancelled_at IS NULL AND cancelled_paid_share IS NULL AND cancellation_operation_id IS NULL)
            OR (cancelled_at IS NOT NULL AND cancelled_paid_share >= 0 AND cancellation_operation_id IS NOT NULL))');

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = N'CK_BookingParticipants_ListPrice')
    EXEC(N'ALTER TABLE commerce.BookingParticipants WITH CHECK
        ADD CONSTRAINT CK_BookingParticipants_ListPrice CHECK (list_price IS NULL OR list_price >= 0)');

-- Legacy rows: snapshot the schedule's current effective price per participant type
-- (BR-63: schedule override, else the tour base price; Child/Infant fall back to Adult).
EXEC(N'UPDATE p
SET p.list_price = CASE p.participant_type
        WHEN ''Child''  THEN COALESCE(s.child_price,  s.adult_price, t.base_price)
        WHEN ''Infant'' THEN COALESCE(s.infant_price, s.adult_price, t.base_price)
        ELSE COALESCE(s.adult_price, t.base_price) END
FROM commerce.BookingParticipants AS p
JOIN commerce.Bookings AS b ON b.booking_id = p.booking_id
JOIN commerce.TourSchedules AS s ON s.schedule_id = b.tour_schedule_id
JOIN commerce.Tours AS t ON t.tour_id = s.tour_id
WHERE p.list_price IS NULL');

COMMIT TRANSACTION;
