namespace TripMate.Domain.Enums;

/// <summary>
/// Matches the payment.PaymentTransactions.installment_type SQL check constraint.
/// </summary>
public enum PaymentInstallmentType
{
    Full = 0,
    Deposit = 1,
    Balance = 2,
}
