namespace TripMate.Domain.Enums;

/// <summary>
/// Matches the commerce.Bookings.payment_plan SQL check constraint.
/// </summary>
public enum BookingPaymentPlan
{
    Full = 0,
    Deposit = 1,
}
