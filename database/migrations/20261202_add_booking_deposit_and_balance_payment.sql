/*
    ISSUE-251: Tour Package Deposit & Balance Settlement
    - Expands commerce.Bookings status ('DepositPaid') and payment_status ('DepositPaid', 'DepositForfeited').
    - Adds payment_plan, deposit_percent_snapshot, deposit_amount, balance_amount, paid_amount,
      balance_due_at, and balance_reminder_stage on commerce.Bookings.
    - Backfills paid_amount = total_amount for already-paid/refunded historical bookings.
    - Adds installment_type on payment.PaymentTransactions with a filtered unique index preventing
      duplicate successful payments per (booking_id, installment_type).
    Safe to run repeatedly (idempotent).
*/
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
GO

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'commerce.Bookings', N'U') IS NULL
        THROW 51000, 'commerce.Bookings must exist before adding deposit and balance columns.', 1;

    IF OBJECT_ID(N'payment.PaymentTransactions', N'U') IS NULL
        THROW 51000, 'payment.PaymentTransactions must exist before adding installment_type.', 1;

    -- Ensure payment_status column is wide enough for 'PartiallyRefunded' (17) and 'DepositForfeited' (16).
    DECLARE @paymentStatusLen INT = (
        SELECT c.max_length
        FROM sys.columns c
        WHERE c.object_id = OBJECT_ID(N'commerce.Bookings')
          AND c.name = N'payment_status');
    IF @paymentStatusLen IS NOT NULL AND @paymentStatusLen < 17
    BEGIN
        ALTER TABLE commerce.Bookings
            ALTER COLUMN payment_status VARCHAR(17) NOT NULL;
    END;

    -- Drop existing status check constraint(s) on commerce.Bookings.status and recreate with DepositPaid.
    DECLARE @statusConstraintName SYSNAME;
    SELECT TOP 1 @statusConstraintName = cc.name
    FROM sys.check_constraints cc
    JOIN sys.columns col
      ON col.object_id = cc.parent_object_id
     AND col.column_id = cc.parent_column_id
    WHERE cc.parent_object_id = OBJECT_ID(N'commerce.Bookings')
      AND col.name = N'status';

    IF @statusConstraintName IS NOT NULL
    BEGIN
        DECLARE @dropStatusSql NVARCHAR(400) =
            N'ALTER TABLE commerce.Bookings DROP CONSTRAINT ' + QUOTENAME(@statusConstraintName) + N';';
        EXEC sys.sp_executesql @dropStatusSql;
    END;

    ALTER TABLE commerce.Bookings WITH CHECK ADD CONSTRAINT CK_Bookings_Status CHECK (
        status IN ('PendingPayment', 'DepositPaid', 'Confirmed', 'Cancelled', 'Completed', 'Expired', 'Interrupted')
    );

    -- Drop existing payment_status check constraint(s) on commerce.Bookings.payment_status and recreate.
    DECLARE @paymentStatusConstraintName SYSNAME;
    SELECT TOP 1 @paymentStatusConstraintName = cc.name
    FROM sys.check_constraints cc
    JOIN sys.columns col
      ON col.object_id = cc.parent_object_id
     AND col.column_id = cc.parent_column_id
    WHERE cc.parent_object_id = OBJECT_ID(N'commerce.Bookings')
      AND col.name = N'payment_status';

    IF @paymentStatusConstraintName IS NOT NULL
    BEGIN
        DECLARE @dropPaymentStatusSql NVARCHAR(400) =
            N'ALTER TABLE commerce.Bookings DROP CONSTRAINT ' + QUOTENAME(@paymentStatusConstraintName) + N';';
        EXEC sys.sp_executesql @dropPaymentStatusSql;
    END;

    ALTER TABLE commerce.Bookings WITH CHECK ADD CONSTRAINT CK_Bookings_PaymentStatus CHECK (
        payment_status IN ('Unpaid', 'DepositPaid', 'Paid', 'DepositForfeited', 'Refunded', 'PartiallyRefunded')
    );

    -- Additive deposit & balance columns on commerce.Bookings.
    IF COL_LENGTH(N'commerce.Bookings', N'payment_plan') IS NULL
        ALTER TABLE commerce.Bookings ADD payment_plan VARCHAR(10) NOT NULL
            CONSTRAINT DF_Bookings_PaymentPlan DEFAULT ('Full');

    IF COL_LENGTH(N'commerce.Bookings', N'deposit_percent_snapshot') IS NULL
        ALTER TABLE commerce.Bookings ADD deposit_percent_snapshot DECIMAL(5,2) NULL;

    IF COL_LENGTH(N'commerce.Bookings', N'deposit_amount') IS NULL
        ALTER TABLE commerce.Bookings ADD deposit_amount DECIMAL(12,2) NULL;

    IF COL_LENGTH(N'commerce.Bookings', N'balance_amount') IS NULL
        ALTER TABLE commerce.Bookings ADD balance_amount DECIMAL(12,2) NOT NULL
            CONSTRAINT DF_Bookings_BalanceAmount DEFAULT (0);

    IF COL_LENGTH(N'commerce.Bookings', N'paid_amount') IS NULL
        ALTER TABLE commerce.Bookings ADD paid_amount DECIMAL(12,2) NOT NULL
            CONSTRAINT DF_Bookings_PaidAmount DEFAULT (0);

    IF COL_LENGTH(N'commerce.Bookings', N'balance_due_at') IS NULL
        ALTER TABLE commerce.Bookings ADD balance_due_at DATETIME2 NULL;

    IF COL_LENGTH(N'commerce.Bookings', N'balance_reminder_stage') IS NULL
        ALTER TABLE commerce.Bookings ADD balance_reminder_stage TINYINT NOT NULL
            CONSTRAINT DF_Bookings_BalanceReminderStage DEFAULT (0);

    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE parent_object_id = OBJECT_ID(N'commerce.Bookings')
          AND name = N'CK_Bookings_PaymentPlan')
    BEGIN
        EXEC sys.sp_executesql N'
            ALTER TABLE commerce.Bookings WITH CHECK ADD CONSTRAINT CK_Bookings_PaymentPlan CHECK (
                payment_plan IN (''Full'', ''Deposit'')
            );';
    END;

    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE parent_object_id = OBJECT_ID(N'commerce.Bookings')
          AND name = N'CK_Bookings_DepositAmounts')
    BEGIN
        EXEC sys.sp_executesql N'
            ALTER TABLE commerce.Bookings WITH CHECK ADD CONSTRAINT CK_Bookings_DepositAmounts CHECK (
                balance_amount >= 0
                AND paid_amount >= 0
                AND (deposit_amount IS NULL OR deposit_amount >= 0)
                AND (deposit_percent_snapshot IS NULL OR (deposit_percent_snapshot >= 10 AND deposit_percent_snapshot <= 90))
            );';
    END;

    -- Backfill paid_amount for historical fully paid / refunded bookings.
    EXEC sys.sp_executesql N'
        UPDATE commerce.Bookings
        SET paid_amount = total_amount
        WHERE payment_status IN (''Paid'', ''Refunded'', ''PartiallyRefunded'')
          AND paid_amount = 0
          AND total_amount > 0;';

    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'commerce.Bookings')
          AND name = N'IX_Bookings_BalanceDueScan')
    BEGIN
        EXEC sys.sp_executesql N'
            CREATE INDEX IX_Bookings_BalanceDueScan
            ON commerce.Bookings(status, balance_due_at)
            WHERE status = ''DepositPaid'';';
    END;

    -- Additive installment_type on payment.PaymentTransactions.
    IF COL_LENGTH(N'payment.PaymentTransactions', N'installment_type') IS NULL
        ALTER TABLE payment.PaymentTransactions ADD installment_type VARCHAR(10) NOT NULL
            CONSTRAINT DF_PaymentTransactions_InstallmentType DEFAULT ('Full');

    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE parent_object_id = OBJECT_ID(N'payment.PaymentTransactions')
          AND name = N'CK_PaymentTransactions_InstallmentType')
    BEGIN
        EXEC sys.sp_executesql N'
            ALTER TABLE payment.PaymentTransactions WITH CHECK ADD CONSTRAINT CK_PaymentTransactions_InstallmentType CHECK (
                installment_type IN (''Full'', ''Deposit'', ''Balance'')
            );';
    END;

    IF EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'payment.PaymentTransactions')
          AND name = N'UX_PaymentTransactions_Booking_Installment_Success'
          AND (filter_definition IS NULL OR filter_definition NOT LIKE N'%Deposit%'))
    BEGIN
        EXEC sys.sp_executesql N'DROP INDEX UX_PaymentTransactions_Booking_Installment_Success ON payment.PaymentTransactions;';
    END;

    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'payment.PaymentTransactions')
          AND name = N'UX_PaymentTransactions_Booking_Installment_Success')
    BEGIN
        EXEC sys.sp_executesql N'
            CREATE UNIQUE INDEX UX_PaymentTransactions_Booking_Installment_Success
            ON payment.PaymentTransactions(booking_id, installment_type)
            WHERE transaction_type = ''Payment'' AND status = ''Success'' AND installment_type IN (''Deposit'', ''Balance'');';
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
