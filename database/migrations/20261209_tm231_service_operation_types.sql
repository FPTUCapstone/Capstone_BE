-- TM-231 slice D (spec §12.4 D3, D4): provider cancellation and refund confirmation reuse the idempotency journal
-- commercial.ServiceProviderRequestOperations, so its operation_type CHECK must accept 'Cancel' and 'Refund'
-- (the column is VARCHAR(10), no shape change). Idempotent: a rerun finds the widened CHECK and does nothing.
-- Rollback: database/migrations/rollback/20261209_tm231_service_operation_types.sql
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

    IF OBJECT_ID(N'commercial.ServiceProviderRequestOperations', N'U') IS NULL
        THROW 51232, 'TM-231 slice D needs commercial.ServiceProviderRequestOperations (20261114_tm225_service_request_lifecycle.sql).', 1;

    DECLARE @operationsId INT = OBJECT_ID(N'commercial.ServiceProviderRequestOperations', N'U');
    DECLARE @alreadyWidened BIT = 0;

    IF OBJECT_ID(N'commercial.CK_ServiceProviderRequestOperations_Type', N'C') IS NOT NULL
    BEGIN
        IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
            WHERE object_id = OBJECT_ID(N'commercial.CK_ServiceProviderRequestOperations_Type', N'C')
                AND parent_object_id = @operationsId)
            THROW 51232, 'CK_ServiceProviderRequestOperations_Type has an incompatible owner.', 1;
        IF EXISTS (SELECT 1 FROM sys.check_constraints
            WHERE object_id = OBJECT_ID(N'commercial.CK_ServiceProviderRequestOperations_Type', N'C')
                AND is_disabled = 0 AND is_not_trusted = 0
                AND definition LIKE N'%''Cancel''%' AND definition LIKE N'%''Refund''%')
            SET @alreadyWidened = 1;
        ELSE
            ALTER TABLE commercial.ServiceProviderRequestOperations DROP CONSTRAINT CK_ServiceProviderRequestOperations_Type;
    END;

    IF @alreadyWidened = 0
        EXEC(N'ALTER TABLE commercial.ServiceProviderRequestOperations WITH CHECK
            ADD CONSTRAINT CK_ServiceProviderRequestOperations_Type
            CHECK (operation_type IN (''Decision'', ''Outcome'', ''Cancel'', ''Refund''));');

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
