/* Rollback of 20261214_uc10_fill_prompt_closed.sql (UC-10 fill prompt).
   Drops the column and its default. Idempotent and safe to run repeatedly.
   Roll back the application first: it reads and writes the column. */
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_SchedulingRequests_FillPromptClosed' AND parent_object_id = OBJECT_ID(N'planning.SchedulingRequests'))
        ALTER TABLE planning.SchedulingRequests DROP CONSTRAINT DF_SchedulingRequests_FillPromptClosed;

    IF COL_LENGTH(N'planning.SchedulingRequests', N'fill_prompt_closed') IS NOT NULL
        ALTER TABLE planning.SchedulingRequests DROP COLUMN fill_prompt_closed;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
