-- Guarded rollback of 20261207_add_booking_participant_checkins.sql.
-- Refuses to run once any presence row exists: dropping the table would silently erase recorded
-- attendance. Back up first; a database that already holds check-in rows needs roll-forward recovery.
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'commerce.BookingParticipantCheckIns', N'U') IS NOT NULL
        EXEC(N'IF EXISTS (SELECT 1 FROM commerce.BookingParticipantCheckIns WITH (UPDLOCK, HOLDLOCK))
            THROW 51410, ''Rollback refused: participant check-in rows exist; roll-forward recovery is required.'', 1;');

    DROP TABLE IF EXISTS commerce.BookingParticipantCheckIns;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
