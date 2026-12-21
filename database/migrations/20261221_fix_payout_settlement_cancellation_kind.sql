/* Forward migration: extend PayoutSettlement.kind to include Cancellation.
   The original 20261112_daily_payout_v6_schema.sql guard only allows
   Advance/Final kinds; rows with kind = 'Cancellation' now exist in
   payment.PayoutSettlement (added by the cancellation-fee settlement feature).
   This script updates the guard check and re-creates the kind constraint
   to include Cancellation. */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- Drop and re-create the kind constraint to allow Cancellation.
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_PayoutSettlement_kind')
    ALTER TABLE payment.PayoutSettlement DROP CONSTRAINT CK_PayoutSettlement_kind;
GO
ALTER TABLE payment.PayoutSettlement ADD CONSTRAINT CK_PayoutSettlement_kind
    CHECK (kind IN (N'Advance', N'Final', N'Cancellation'));
GO
