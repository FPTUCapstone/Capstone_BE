-- TM-231 Unified Service Booking (spec §6, §12.2 B1).
-- Additive and idempotent: payment policy on services, payment/cancellation/refund snapshot on bookings,
-- two new booking statuses, service offers for hotel inquiries and payOS payment attempts.
-- Existing services and bookings become PayAtVenue / Unpaid / None, so the current request flow is unchanged.
-- Rollback: database/migrations/rollback/20261208_tm231_unified_service_booking.sql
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

    IF OBJECT_ID(N'commercial.Services', N'U') IS NULL
        OR OBJECT_ID(N'commercial.ServiceBookings', N'U') IS NULL
        OR OBJECT_ID(N'commercial.StayInquiries', N'U') IS NULL
        THROW 51230, 'TM-231 needs commercial.Services, ServiceBookings and StayInquiries. Apply the earlier migrations first.', 1;
    IF OBJECT_ID(N'payment.OperatorPaymentChannels', N'U') IS NULL
        THROW 51230, 'TM-231 needs payment.OperatorPaymentChannels (20261125_direct_operator_payment_refund_foundation.sql).', 1;

    -- =====================================================================
    -- 1. commercial.Services: payment policy (P1-P3)
    -- =====================================================================
    IF COL_LENGTH(N'commercial.Services', N'payment_policy') IS NULL
        EXEC(N'ALTER TABLE commercial.Services ADD payment_policy NVARCHAR(20) NOT NULL
            CONSTRAINT DF_Services_PaymentPolicy DEFAULT (N''PayAtVenue'') WITH VALUES;');
    IF COL_LENGTH(N'commercial.Services', N'deposit_percent') IS NULL
        EXEC(N'ALTER TABLE commercial.Services ADD deposit_percent TINYINT NULL;');
    IF OBJECT_ID(N'commercial.CK_Services_PaymentPolicy', N'C') IS NULL
        EXEC(N'ALTER TABLE commercial.Services WITH CHECK ADD CONSTRAINT CK_Services_PaymentPolicy
            CHECK (payment_policy IN (N''PayAtVenue'', N''Full'', N''Deposit''));');
    IF OBJECT_ID(N'commercial.CK_Services_DepositPercent', N'C') IS NULL
        EXEC(N'ALTER TABLE commercial.Services WITH CHECK ADD CONSTRAINT CK_Services_DepositPercent
            CHECK ((payment_policy = N''Deposit'' AND deposit_percent IS NOT NULL AND deposit_percent BETWEEN 10 AND 90)
                OR (payment_policy <> N''Deposit'' AND deposit_percent IS NULL));');

    -- =====================================================================
    -- 2. commercial.ServiceBookings: snapshot, payment, cancellation, refund (SB-04, P4-P6)
    -- =====================================================================
    IF COL_LENGTH(N'commercial.ServiceBookings', N'payment_policy') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD payment_policy NVARCHAR(20) NOT NULL
            CONSTRAINT DF_ServiceBookings_PaymentPolicy DEFAULT (N''PayAtVenue'') WITH VALUES;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'deposit_percent') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD deposit_percent TINYINT NULL;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'amount_due_online') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD amount_due_online DECIMAL(12,2) NOT NULL
            CONSTRAINT DF_ServiceBookings_AmountDueOnline DEFAULT (0) WITH VALUES;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'amount_paid') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD amount_paid DECIMAL(12,2) NOT NULL
            CONSTRAINT DF_ServiceBookings_AmountPaid DEFAULT (0) WITH VALUES;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'payment_status') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD payment_status NVARCHAR(20) NOT NULL
            CONSTRAINT DF_ServiceBookings_PaymentStatus DEFAULT (N''Unpaid'') WITH VALUES;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'payment_deadline') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD payment_deadline DATETIME2 NULL;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'paid_at') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD paid_at DATETIME2 NULL;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'cancelled_by') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD cancelled_by NVARCHAR(20) NULL;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'cancellation_reason') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD cancellation_reason NVARCHAR(1000) NULL;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'cancelled_at') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD cancelled_at DATETIME2 NULL;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'refund_status') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD refund_status NVARCHAR(20) NOT NULL
            CONSTRAINT DF_ServiceBookings_RefundStatus DEFAULT (N''None'') WITH VALUES;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'refund_amount') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD refund_amount DECIMAL(12,2) NOT NULL
            CONSTRAINT DF_ServiceBookings_RefundAmount DEFAULT (0) WITH VALUES;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'refund_reference') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD refund_reference NVARCHAR(100) NULL;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'refunded_at') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD refunded_at DATETIME2 NULL;');
    IF COL_LENGTH(N'commercial.ServiceBookings', N'offer_id') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings ADD offer_id BIGINT NULL;');

    IF OBJECT_ID(N'commercial.CK_ServiceBookings_PaymentPolicy', N'C') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT CK_ServiceBookings_PaymentPolicy
            CHECK (payment_policy IN (N''PayAtVenue'', N''Full'', N''Deposit''));');
    IF OBJECT_ID(N'commercial.CK_ServiceBookings_DepositPercent', N'C') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT CK_ServiceBookings_DepositPercent
            CHECK ((payment_policy = N''Deposit'' AND deposit_percent IS NOT NULL AND deposit_percent BETWEEN 10 AND 90)
                OR (payment_policy <> N''Deposit'' AND deposit_percent IS NULL));');
    IF OBJECT_ID(N'commercial.CK_ServiceBookings_PaymentStatus', N'C') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT CK_ServiceBookings_PaymentStatus
            CHECK (payment_status IN (N''Unpaid'', N''DepositPaid'', N''Paid''));');
    IF OBJECT_ID(N'commercial.CK_ServiceBookings_CancelledBy', N'C') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT CK_ServiceBookings_CancelledBy
            CHECK (cancelled_by IS NULL OR cancelled_by IN (N''Traveler'', N''Provider'', N''System''));');
    IF OBJECT_ID(N'commercial.CK_ServiceBookings_RefundStatus', N'C') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT CK_ServiceBookings_RefundStatus
            CHECK (refund_status IN (N''None'', N''Pending'', N''Completed''));');
    IF OBJECT_ID(N'commercial.CK_ServiceBookings_PaymentAmounts', N'C') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT CK_ServiceBookings_PaymentAmounts
            CHECK (amount_due_online >= 0 AND amount_paid >= 0 AND refund_amount >= 0);');

    -- Widen the status CHECK with AwaitingPayment and PaymentExpired (spec §4). The constraint name is
    -- fixed by 20261114_tm225_service_request_lifecycle.sql; it is replaced only while it lacks the new values.
    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE object_id = OBJECT_ID(N'commercial.CK_ServiceBookings_RequestStatus')
            AND definition LIKE N'%AwaitingPayment%' AND definition LIKE N'%PaymentExpired%')
    BEGIN
        IF OBJECT_ID(N'commercial.CK_ServiceBookings_RequestStatus', N'C') IS NOT NULL
            EXEC(N'ALTER TABLE commercial.ServiceBookings DROP CONSTRAINT CK_ServiceBookings_RequestStatus;');
        EXEC(N'ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT CK_ServiceBookings_RequestStatus
            CHECK (status IN (''Pending'', ''Confirmed'', ''Cancelled'', ''Completed'', ''PendingConfirmation'',
                ''Rejected'', ''Expired'', ''NoShow'', ''AwaitingPayment'', ''PaymentExpired''));');
    END;

    -- =====================================================================
    -- 3. commercial.ServiceOffers: structured offer answering a hotel inquiry (D4, SB-12, SB-13, P9)
    -- =====================================================================
    IF OBJECT_ID(N'commercial.ServiceOffers', N'U') IS NULL
        EXEC(N'CREATE TABLE commercial.ServiceOffers (
            offer_id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ServiceOffers PRIMARY KEY,
            stay_inquiry_id BIGINT NOT NULL,
            service_id BIGINT NOT NULL,
            provider_user_id BIGINT NOT NULL,
            start_datetime DATETIME2 NOT NULL,
            end_datetime DATETIME2 NOT NULL,
            quantity INT NOT NULL,
            total_price DECIMAL(12,2) NOT NULL,
            note NVARCHAR(1000) NULL,
            status VARCHAR(20) NOT NULL,
            expires_at DATETIME2 NOT NULL,
            service_booking_id BIGINT NULL,
            created_at DATETIME2 NOT NULL,
            row_version ROWVERSION NOT NULL,
            CONSTRAINT FK_ServiceOffers_Inquiry FOREIGN KEY (stay_inquiry_id) REFERENCES commercial.StayInquiries(inquiry_id),
            CONSTRAINT FK_ServiceOffers_Service FOREIGN KEY (service_id) REFERENCES commercial.Services(service_id),
            CONSTRAINT FK_ServiceOffers_Provider FOREIGN KEY (provider_user_id) REFERENCES dbo.Users(user_id),
            CONSTRAINT FK_ServiceOffers_Booking FOREIGN KEY (service_booking_id) REFERENCES commercial.ServiceBookings(service_booking_id),
            CONSTRAINT CK_ServiceOffers_Status CHECK (status IN (''Open'', ''Accepted'', ''Expired'', ''Withdrawn'')),
            CONSTRAINT CK_ServiceOffers_Quantity CHECK (quantity > 0),
            CONSTRAINT CK_ServiceOffers_TotalPrice CHECK (total_price >= 0),
            CONSTRAINT CK_ServiceOffers_DateOrder CHECK (end_datetime > start_datetime)
        );');
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commercial.ServiceOffers') AND name = N'UX_ServiceOffers_OpenPerInquiry')
        EXEC(N'CREATE UNIQUE INDEX UX_ServiceOffers_OpenPerInquiry ON commercial.ServiceOffers(stay_inquiry_id) WHERE status = ''Open'';');
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commercial.ServiceOffers') AND name = N'IX_ServiceOffers_Inquiry')
        EXEC(N'CREATE INDEX IX_ServiceOffers_Inquiry ON commercial.ServiceOffers(stay_inquiry_id, offer_id);');

    IF OBJECT_ID(N'commercial.FK_ServiceBookings_Offer', N'F') IS NULL
        EXEC(N'ALTER TABLE commercial.ServiceBookings WITH CHECK ADD CONSTRAINT FK_ServiceBookings_Offer
            FOREIGN KEY (offer_id) REFERENCES commercial.ServiceOffers(offer_id);');
    -- SB-13: accepting an offer is idempotent; at most one booking points at an offer.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commercial.ServiceBookings') AND name = N'UX_ServiceBookings_Offer')
        EXEC(N'CREATE UNIQUE INDEX UX_ServiceBookings_Offer ON commercial.ServiceBookings(offer_id) WHERE offer_id IS NOT NULL;');

    -- =====================================================================
    -- 4. commercial.ServicePaymentAttempts: payOS links into the provider's own channel (SB-06, SB-07)
    --    Order codes live in [7_000_000_000_000_000, 7_001_000_000_000_000), apart from commission (8...).
    -- =====================================================================
    IF OBJECT_ID(N'commercial.ServicePaymentAttempts', N'U') IS NULL
        EXEC(N'CREATE TABLE commercial.ServicePaymentAttempts (
            attempt_id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ServicePaymentAttempts PRIMARY KEY,
            service_booking_id BIGINT NOT NULL,
            order_code BIGINT NOT NULL,
            gateway VARCHAR(20) NOT NULL,
            amount_vnd BIGINT NOT NULL,
            status VARCHAR(20) NOT NULL,
            payment_link_id VARCHAR(100) NULL,
            checkout_url VARCHAR(2000) NULL,
            gateway_reference VARCHAR(150) NULL,
            channel_id BIGINT NOT NULL,
            channel_version INT NOT NULL,
            checksum_key_ref NVARCHAR(500) NULL,
            created_at DATETIME2(7) NOT NULL,
            updated_at DATETIME2(7) NOT NULL,
            expires_at DATETIME2(7) NOT NULL,
            row_version ROWVERSION NOT NULL,
            CONSTRAINT FK_ServicePaymentAttempts_Booking FOREIGN KEY (service_booking_id) REFERENCES commercial.ServiceBookings(service_booking_id),
            CONSTRAINT FK_ServicePaymentAttempts_Channel FOREIGN KEY (channel_id) REFERENCES payment.OperatorPaymentChannels(channel_id),
            CONSTRAINT CK_ServicePaymentAttempts_Order CHECK (order_code >= 7000000000000000 AND order_code < 7001000000000000),
            CONSTRAINT CK_ServicePaymentAttempts_Amount CHECK (amount_vnd > 0),
            CONSTRAINT CK_ServicePaymentAttempts_Gateway CHECK (gateway IN (''Mock'', ''PayOS'')),
            CONSTRAINT CK_ServicePaymentAttempts_Status CHECK (status IN (''Creating'', ''Pending'', ''Success'', ''Cancelled'', ''Expired''))
        );');
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commercial.ServicePaymentAttempts') AND name = N'UX_ServicePaymentAttempts_Order')
        EXEC(N'CREATE UNIQUE INDEX UX_ServicePaymentAttempts_Order ON commercial.ServicePaymentAttempts(order_code);');
    -- SB-06: one open attempt per booking is reused.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commercial.ServicePaymentAttempts') AND name = N'UX_ServicePaymentAttempts_ActivePerBooking')
        EXEC(N'CREATE UNIQUE INDEX UX_ServicePaymentAttempts_ActivePerBooking ON commercial.ServicePaymentAttempts(service_booking_id)
            WHERE status IN (''Creating'', ''Pending'');');
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commercial.ServicePaymentAttempts') AND name = N'UX_ServicePaymentAttempts_Reference')
        EXEC(N'CREATE UNIQUE INDEX UX_ServicePaymentAttempts_Reference ON commercial.ServicePaymentAttempts(gateway, gateway_reference)
            WHERE gateway_reference IS NOT NULL;');
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commercial.ServicePaymentAttempts') AND name = N'IX_ServicePaymentAttempts_Booking')
        EXEC(N'CREATE INDEX IX_ServicePaymentAttempts_Booking ON commercial.ServicePaymentAttempts(service_booking_id, attempt_id);');

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
