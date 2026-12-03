SET XACT_ABORT ON;
BEGIN TRANSACTION;
ALTER TABLE payment.DirectRefundCases DROP CONSTRAINT IF EXISTS CK_DirectRefundCases_SourceType;
ALTER TABLE payment.DirectRefundCases WITH CHECK ADD CONSTRAINT CK_DirectRefundCases_SourceType
    CHECK (source_type IN ('PolicyCancellation', 'ToCancellation', 'EmergencyEvent', 'PostTripComplaint', 'LatePayment'));
COMMIT TRANSACTION;
