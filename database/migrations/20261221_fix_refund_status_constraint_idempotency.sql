/* Forward migration: make CK_Refunds_Status addition idempotent.
   The original 20261021_add_refund_processing_lifecycle.sql runs
   ALTER TABLE … ADD CONSTRAINT CK_Refunds_Status unconditionally, which
   fails when a re-run encounters the constraint already in place.
   This script is a no-op when the constraint already exists. */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE parent_object_id = OBJECT_ID(N'payment.Refunds')
                 AND name = N'CK_Refunds_Status')
BEGIN
    -- Drop any older status constraint (different name) before adding the canonical one.
    DECLARE @statusConstraint sysname;
    DECLARE @dropSql nvarchar(max);
    SELECT @statusConstraint = cc.name
    FROM sys.check_constraints AS cc
    WHERE cc.parent_object_id = OBJECT_ID(N'payment.Refunds')
      AND cc.definition LIKE N'%status%'
      AND cc.definition LIKE N'%Pending%';
    IF @statusConstraint IS NOT NULL
    BEGIN
        SET @dropSql = N'ALTER TABLE payment.Refunds DROP CONSTRAINT ' + QUOTENAME(@statusConstraint) + N';';
        EXECUTE (@dropSql);
    END;
    ALTER TABLE payment.Refunds ADD CONSTRAINT CK_Refunds_Status
        CHECK (status IN ('Pending','Processing','RetryPending','ManualReview','Processed','Failed','Rejected','Escalated'));
END;

COMMIT TRANSACTION;
