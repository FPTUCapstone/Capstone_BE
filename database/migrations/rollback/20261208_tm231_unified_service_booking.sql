-- Guarded rollback of 20261208_tm231_unified_service_booking.sql (TM-231).
-- Refuses to run (51231) while any TM-231 data exists: an offer, a payment attempt, a booking in a new status,
-- or any service/booking that left the legacy PayAtVenue / Unpaid / None state. Dropping that data would
-- silently erase payments or refunds owed; such a database needs roll-forward recovery instead.
-- Idempotent: a second run finds nothing to drop.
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

    -- ---------------------------------------------------------------------
    -- 1. Refuse while TM-231 data exists (locks held until commit).
    -- ---------------------------------------------------------------------
    IF OBJECT_ID(N'commercial.ServiceOffers', N'U') IS NOT NULL
        EXEC(N'IF EXISTS (SELECT 1 FROM commercial.ServiceOffers WITH (UPDLOCK, HOLDLOCK))
            THROW 51231, ''Rollback refused: service offers exist; roll-forward recovery is required.'', 1;');
    IF OBJECT_ID(N'commercial.ServicePaymentAttempts', N'U') IS NOT NULL
        EXEC(N'IF EXISTS (SELECT 1 FROM commercial.ServicePaymentAttempts WITH (UPDLOCK, HOLDLOCK))
            THROW 51231, ''Rollback refused: service payment attempts exist; roll-forward recovery is required.'', 1;');
    IF EXISTS (SELECT 1 FROM commercial.ServiceBookings WITH (UPDLOCK, HOLDLOCK)
               WHERE status IN ('AwaitingPayment', 'PaymentExpired'))
        THROW 51231, 'Rollback refused: bookings in AwaitingPayment/PaymentExpired exist; roll-forward recovery is required.', 1;
    IF COL_LENGTH(N'commercial.ServiceBookings', N'payment_status') IS NOT NULL
        EXEC(N'IF EXISTS (SELECT 1 FROM commercial.ServiceBookings WITH (UPDLOCK, HOLDLOCK)
                WHERE payment_policy <> N''PayAtVenue'' OR deposit_percent IS NOT NULL
                    OR amount_due_online <> 0 OR amount_paid <> 0 OR payment_status <> N''Unpaid''
                    OR payment_deadline IS NOT NULL OR paid_at IS NOT NULL
                    OR cancelled_by IS NOT NULL OR cancellation_reason IS NOT NULL OR cancelled_at IS NOT NULL
                    OR refund_status <> N''None'' OR refund_amount <> 0 OR refund_reference IS NOT NULL
                    OR refunded_at IS NOT NULL OR offer_id IS NOT NULL)
            THROW 51231, ''Rollback refused: bookings hold TM-231 payment, cancellation or refund data; roll-forward recovery is required.'', 1;');
    IF COL_LENGTH(N'commercial.Services', N'payment_policy') IS NOT NULL
        EXEC(N'IF EXISTS (SELECT 1 FROM commercial.Services WITH (UPDLOCK, HOLDLOCK)
                WHERE payment_policy <> N''PayAtVenue'' OR deposit_percent IS NOT NULL)
            THROW 51231, ''Rollback refused: services use a TM-231 payment policy; roll-forward recovery is required.'', 1;');

    -- ---------------------------------------------------------------------
    -- Later settlement columns depend on TM-231. Never discard a recorded handover or transfer.
    IF COL_LENGTH(N'commercial.ServiceBookings', N'fulfilment_json') IS NOT NULL
        EXEC(N'IF EXISTS (SELECT 1 FROM commercial.ServiceBookings WITH (UPDLOCK, HOLDLOCK)
                WHERE fulfilment_json IS NOT NULL OR needs_review = 1)
            THROW 51231, ''Rollback refused: booking fulfilment records exist.'', 1;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'refund_settled') IS NOT NULL
        EXEC(N'IF EXISTS (SELECT 1 FROM commercial.ServiceBookings WITH (UPDLOCK, HOLDLOCK)
                WHERE refund_settled <> 0 OR refund_reported <> 0 OR refund_reported_at IS NOT NULL OR refund_disputed_at IS NOT NULL)
            THROW 51231, ''Rollback refused: booking refund reviews exist.'', 1;');

    DROP INDEX IF EXISTS IX_ServiceBookings_review ON commercial.ServiceBookings;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS CK_ServiceBooking_RefundBalance;
    -- SQL Server generates names for the two money defaults.
    DECLARE @dropDefaults nvarchar(max) = N'';
    SELECT @dropDefaults = STRING_AGG(CAST(N'ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT '
        + QUOTENAME(d.name) + N';' AS nvarchar(max)), N' ')
    FROM sys.default_constraints d
    WHERE d.parent_object_id = OBJECT_ID(N'commercial.ServiceBookings')
      AND COL_NAME(d.parent_object_id, d.parent_column_id) IN (N'refund_settled', N'refund_reported', N'needs_review');
    IF @dropDefaults IS NOT NULL EXEC sys.sp_executesql @dropDefaults;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS refund_settled;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS refund_reported;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS refund_reported_at;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS refund_disputed_at;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS needs_review;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS fulfilment_json;

    -- 2. Offers link and new tables.
    -- ---------------------------------------------------------------------
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commercial.ServiceBookings') AND name = N'UX_ServiceBookings_Offer')
        DROP INDEX UX_ServiceBookings_Offer ON commercial.ServiceBookings;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS FK_ServiceBookings_Offer;
    DROP TABLE IF EXISTS commercial.ServicePaymentAttempts;
    DROP TABLE IF EXISTS commercial.ServiceOffers;

    -- ---------------------------------------------------------------------
    -- 3. commercial.ServiceBookings: restore the TM-225 status CHECK, then drop TM-231 constraints and columns.
    -- ---------------------------------------------------------------------
    IF EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE object_id = OBJECT_ID(N'commercial.CK_ServiceBookings_RequestStatus')
            AND (definition LIKE N'%AwaitingPayment%' OR definition LIKE N'%PaymentExpired%'))
    BEGIN
        ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT CK_ServiceBookings_RequestStatus;
        ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT CK_ServiceBookings_RequestStatus
            CHECK (status IN ('Pending', 'Confirmed', 'Cancelled', 'Completed', 'PendingConfirmation',
                'Rejected', 'Expired', 'NoShow'));
    END;

    -- One statement per object, so every drop is individually guarded.
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS CK_ServiceBookings_PaymentPolicy;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS CK_ServiceBookings_DepositPercent;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS CK_ServiceBookings_PaymentStatus;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS CK_ServiceBookings_CancelledBy;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS CK_ServiceBookings_RefundStatus;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS CK_ServiceBookings_PaymentAmounts;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS DF_ServiceBookings_PaymentPolicy;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS DF_ServiceBookings_AmountDueOnline;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS DF_ServiceBookings_AmountPaid;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS DF_ServiceBookings_PaymentStatus;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS DF_ServiceBookings_RefundStatus;
    ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT IF EXISTS DF_ServiceBookings_RefundAmount;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS payment_policy;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS deposit_percent;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS amount_due_online;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS amount_paid;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS payment_status;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS payment_deadline;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS paid_at;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS cancelled_by;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS cancellation_reason;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS cancelled_at;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS refund_status;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS refund_amount;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS refund_reference;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS refunded_at;
    ALTER TABLE commercial.ServiceBookings DROP COLUMN IF EXISTS offer_id;

    -- ---------------------------------------------------------------------
    -- 4. commercial.Services.
    -- ---------------------------------------------------------------------
    ALTER TABLE commercial.Services DROP CONSTRAINT IF EXISTS CK_Services_PaymentPolicy;
    ALTER TABLE commercial.Services DROP CONSTRAINT IF EXISTS CK_Services_DepositPercent;
    ALTER TABLE commercial.Services DROP CONSTRAINT IF EXISTS DF_Services_PaymentPolicy;
    ALTER TABLE commercial.Services DROP COLUMN IF EXISTS payment_policy;
    ALTER TABLE commercial.Services DROP COLUMN IF EXISTS deposit_percent;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
