-- Guarded rollback of 20261209_tm231_service_operation_types.sql (TM-231 slice D).
-- Refuses (51233) while a stored 'Cancel' or 'Refund' operation exists: those rows are the idempotency record of
-- cancellations and refund confirmations, and the narrower CHECK would reject them. Idempotent.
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

    IF OBJECT_ID(N'commercial.ServiceProviderRequestOperations', N'U') IS NOT NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM commercial.ServiceProviderRequestOperations WITH (UPDLOCK, HOLDLOCK)
                   WHERE operation_type IN ('Cancel', 'Refund'))
            THROW 51233, 'Rollback refused: provider cancellation or refund operations exist; roll-forward recovery is required.', 1;

        IF OBJECT_ID(N'commercial.CK_ServiceProviderRequestOperations_Type', N'C') IS NOT NULL
            ALTER TABLE commercial.ServiceProviderRequestOperations DROP CONSTRAINT CK_ServiceProviderRequestOperations_Type;
        EXEC(N'ALTER TABLE commercial.ServiceProviderRequestOperations WITH CHECK
            ADD CONSTRAINT CK_ServiceProviderRequestOperations_Type
            CHECK (operation_type IN (''Decision'', ''Outcome''));');
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
