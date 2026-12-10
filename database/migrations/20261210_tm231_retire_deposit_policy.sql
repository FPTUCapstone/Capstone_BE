-- TM-231: the percentage deposit policy is retired (developer decision 10/12/2026). Services that still use it
-- go back to PayAtVenue, so no new Deposit request can be made. Bookings keep the policy snapshot they were made
-- with, and the CHECK constraints are untouched, so a Deposit booking already in flight is still read and finished.
-- Forward-only data change (the previous percentages are not kept); idempotent: a rerun finds nothing to change.
SET XACT_ABORT ON;
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

BEGIN TRY
    BEGIN TRANSACTION;

    -- Dynamic SQL: on a database where the TM-231 migration has not run yet the column does not exist at compile time.
    IF COL_LENGTH(N'commercial.Services', N'payment_policy') IS NOT NULL
        EXEC(N'UPDATE commercial.Services SET payment_policy = N''PayAtVenue'', deposit_percent = NULL
               WHERE payment_policy = N''Deposit'';');

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
