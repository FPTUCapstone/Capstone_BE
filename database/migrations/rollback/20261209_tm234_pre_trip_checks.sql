-- Rollback of 20261209_tm234_pre_trip_checks.sql.
-- The rows only record which chain was already checked on which date. Dropping them while the
-- evening window (19:00-23:59 Asia/Ho_Chi_Minh) is open can send that evening's notice again, so
-- run it outside the window with PreTripCheck:Enabled=false.
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    DROP TABLE IF EXISTS trip.PreTripChecks;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
