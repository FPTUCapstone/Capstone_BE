/* Rollback of 20261210_add_scheduling_request_flexibility.sql (UC-10 phase 1a).
   Drops the stored choices. Idempotent and safe to run repeatedly.
   Roll back the application first: it reads and writes both columns. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_SchedulingRequests_AllowShorterVisits' AND parent_object_id = OBJECT_ID(N'planning.SchedulingRequests'))
        ALTER TABLE planning.SchedulingRequests DROP CONSTRAINT DF_SchedulingRequests_AllowShorterVisits;

    IF EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_SchedulingRequests_LunchBreak' AND parent_object_id = OBJECT_ID(N'planning.SchedulingRequests'))
        ALTER TABLE planning.SchedulingRequests DROP CONSTRAINT DF_SchedulingRequests_LunchBreak;

    IF COL_LENGTH(N'planning.SchedulingRequests', N'allow_shorter_visits') IS NOT NULL
        ALTER TABLE planning.SchedulingRequests DROP COLUMN allow_shorter_visits;

    IF COL_LENGTH(N'planning.SchedulingRequests', N'lunch_break') IS NOT NULL
        ALTER TABLE planning.SchedulingRequests DROP COLUMN lunch_break;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;