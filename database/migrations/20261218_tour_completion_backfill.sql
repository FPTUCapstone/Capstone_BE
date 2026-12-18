-- Tour Completion Service backfill (Report 3: "sets a booking to Completed after the tour ends").
-- Before this release nothing completed tour bookings, so ended trips stayed "Upcoming",
-- could not be reviewed (UC-33) and never received the TM-247 review reminder.
-- Idempotent: only rows still Confirmed / Scheduled whose departure already ended are touched.
-- Cancelled, Expired, Interrupted bookings and Cancelled / EmergencyStopped departures are left as is.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

DECLARE @now DATETIME2 = SYSUTCDATETIME();
DECLARE @completed TABLE (booking_id BIGINT NOT NULL PRIMARY KEY, schedule_id BIGINT NOT NULL,
                          end_datetime DATETIME2 NOT NULL);

UPDATE b
SET b.status = 'Completed'
OUTPUT inserted.booking_id, inserted.tour_schedule_id, s.end_datetime
    INTO @completed (booking_id, schedule_id, end_datetime)
FROM commerce.Bookings AS b
JOIN commerce.TourSchedules AS s ON s.schedule_id = b.tour_schedule_id
WHERE b.status = 'Confirmed'
  AND s.end_datetime <= @now
  AND s.status IN ('Scheduled', 'Completed');

INSERT INTO dbo.AuditLogs (actor_user_id, action_type, affected_entity, affected_entity_id,
                           before_data, after_data, result, reason, created_at)
SELECT NULL, 'BOOKING_COMPLETED', 'Booking', c.booking_id,
       N'{"status":"Confirmed"}',
       CONCAT(N'{"status":"Completed","scheduleId":', c.schedule_id, N',"backfill":true}'),
       'Success', N'Tour departure ended (backfill 20261218).', @now
FROM @completed AS c;

UPDATE commerce.TourSchedules
SET status = 'Completed'
WHERE status = 'Scheduled'
  AND end_datetime <= @now;

COMMIT TRANSACTION;
