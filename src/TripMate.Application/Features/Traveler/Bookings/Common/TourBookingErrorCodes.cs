namespace TripMate.Application.Features.Traveler.Bookings.Common;

public static class TourBookingErrorCodes
{
    public const string AccessRequired = "tour_booking.access_required";
    public const string ScheduleNotFound = "tour_booking.schedule_not_found";
    public const string ScheduleNotOpen = "tour_booking.schedule_not_open";
    public const string BookingCutoffReached = "tour_booking.booking_cutoff_reached";
    /// <summary>BR-216: the Tour Operator has an unsettled overdue refund transfer.</summary>
    public const string OperatorBookingsSuspended = "tour_booking.operator_bookings_suspended";
    public const string DepositNotEligible = "tour_booking.deposit_not_eligible";
    public const string InsufficientCapacity = "tour_booking.insufficient_capacity";
    public const string VoucherNotFound = "tour_booking.voucher_not_found";
    public const string VoucherNotEligible = "tour_booking.voucher_not_eligible";
    public const string VoucherMinimumNotMet = "tour_booking.voucher_minimum_not_met";
    public const string VoucherUsageLimitReached = "tour_booking.voucher_usage_limit_reached";
    public const string ParticipantsRequired = "tour_booking.participants_required";
    public const string IdempotencyKeyRequired = "tour_booking.idempotency_key_required";
    public const string IdempotencyKeyPayloadMismatch = "tour_booking.idempotency_key_payload_mismatch";
    public const string TooManyUnpaidBookings = "tour_booking.too_many_unpaid_bookings";
    public const string BookingNotFound = "tour_booking.booking_not_found";
    public const string EmergencyStatusNotFound = "tour_booking.emergency_status_not_found";
    public const string TourItineraryNotBookable = "tour_booking.itinerary_not_bookable";
}