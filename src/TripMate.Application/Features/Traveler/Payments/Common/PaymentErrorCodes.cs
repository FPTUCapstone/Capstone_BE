namespace TripMate.Application.Features.Traveler.Payments.Common;

public static class PaymentErrorCodes
{
    public const string PaymentBookingNotEligible = "PAYMENT_BOOKING_NOT_ELIGIBLE";
    public const string PaymentBookingExpired = "PAYMENT_BOOKING_EXPIRED";
    public const string PaymentBookingCutoffReached = "PAYMENT_BOOKING_CUTOFF_REACHED";
    public const string PaymentBalanceDeadlinePassed = "PAYMENT_BALANCE_DEADLINE_PASSED";
    public const string PaymentNotFound = "PAYMENT_NOT_FOUND";
    public const string PaymentGatewayUnavailable = "PAYMENT_GATEWAY_UNAVAILABLE";
    public const string PaymentMockDisabled = "PAYMENT_MOCK_DISABLED";
    public const string PaymentCallbackInvalid = "PAYMENT_CALLBACK_INVALID";
    public const string AccessDenied = "payment.access_denied";
    public const string ChannelNotReady = "payment.channel_not_ready";
    public const string PaymentReconciliationRequired = "payment.reconciliation_required";
}