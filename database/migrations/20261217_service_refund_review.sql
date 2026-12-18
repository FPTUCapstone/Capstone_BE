SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('commercial.ServiceBookings', 'refund_settled') IS NULL
BEGIN
    -- A legacy reopened booking can include a previous payout even when its reference was cleared.
    -- Require manual reconciliation instead of treating a historical payment as still owed.
    IF EXISTS (SELECT 1 FROM commercial.ServiceBookings b WHERE b.refund_status = 'Pending'
        AND (b.refund_reference IS NOT NULL OR EXISTS (SELECT 1 FROM dbo.AuditLogs a
            WHERE a.affected_entity_id = b.service_booking_id AND a.action_type = 'ServiceBookingRefundConfirmed')))
        THROW 51051, 'Reconcile legacy reopened refunds before migration.', 1;
    ALTER TABLE commercial.ServiceBookings ADD
        refund_settled decimal(12,2) NOT NULL DEFAULT 0,
        refund_reported decimal(12,2) NOT NULL DEFAULT 0,
        refund_reported_at datetime2 NULL,
        refund_disputed_at datetime2 NULL;

    -- Preserve historical closed transfers. Never pay a legacy reference again automatically.
    EXEC(N'UPDATE commercial.ServiceBookings SET refund_settled = refund_amount WHERE refund_status = ''Completed'';

        ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT CK_ServiceBooking_RefundBalance
        CHECK (refund_reported >= 0 AND refund_settled >= 0 AND refund_settled + refund_reported <= refund_amount);');
END;
COMMIT;
