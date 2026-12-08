namespace TripMate.Domain.Entities;

/// <summary>TM-231 §12.3: what one verified payment did to a service booking.</summary>
public enum ServicePaymentOutcome
{
    /// <summary>C8: paid in time while awaiting payment.</summary>
    Confirmed,

    /// <summary>C9: paid in time, the expiry job had already run, and the capacity was still free.</summary>
    Reinstated,

    /// <summary>C9/C10: the booking cannot be confirmed (late, capacity taken, cancelled); the money is to be refunded.</summary>
    RefundPending,

    /// <summary>C11: the booking was already paid; this second payment is to be refunded.</summary>
    DuplicateRefund,
}