using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Common;

public sealed record TourBookingDepositQuote(
    bool AllowDeposit,
    bool DepositEligible,
    string? DepositIneligibleReason,
    decimal? DepositPercent,
    int? BalanceDueDaysBeforeDeparture,
    DateTimeOffset? BalanceDueAtUtc,
    decimal? DepositAmount,
    decimal BalanceAmount)
{
    public const string ReasonNotEnabled = "NotEnabled";
    public const string ReasonBalanceDeadlinePassed = "BalanceDeadlinePassed";
    public const string ReasonBalanceDeadlineTooSoon = "BalanceDeadlineTooSoon";
    public const string ReasonZeroOrMinimalTotal = "ZeroOrMinimalTotal";
}

/// <summary>
/// Pure deposit and balance calculation shared by UC-27 Quote and Create Tour Booking (ISSUE-251).
/// Deposit is calculated after voucher discount on TotalAmount and rounded to whole VND
/// (MidpointRounding.AwayFromZero); balance is TotalAmount - depositAmount so both installments
/// always sum to TotalAmount without rounding drift.
/// </summary>
public static class TourBookingDepositCalculator
{
    /// <summary>
    /// Minimum buffer required before the balance settlement deadline so a traveler who selects
    /// deposit payment always has at least 48 hours to pay the remaining balance.
    /// </summary>
    public static readonly TimeSpan MinLeadBeforeBalanceDeadline = TimeSpan.FromHours(48);

    public static TourBookingDepositQuote Evaluate(
        Tour tour,
        TourSchedule schedule,
        decimal totalAmount,
        DateTimeOffset nowUtc)
    {
        if (!tour.AllowDeposit
            || !tour.DepositPercent.HasValue
            || !tour.BalanceDueDaysBeforeDeparture.HasValue)
        {
            return new TourBookingDepositQuote(
                AllowDeposit: false,
                DepositEligible: false,
                DepositIneligibleReason: TourBookingDepositQuote.ReasonNotEnabled,
                DepositPercent: null,
                BalanceDueDaysBeforeDeparture: null,
                BalanceDueAtUtc: null,
                DepositAmount: null,
                BalanceAmount: 0m);
        }

        decimal depositPercent = tour.DepositPercent.Value;
        int dueDays = tour.BalanceDueDaysBeforeDeparture.Value;
        DateTimeOffset balanceDueAtUtc = schedule.StartAtUtc.AddDays(-dueDays);
        DateTimeOffset utcNow = nowUtc.ToUniversalTime();

        if (utcNow >= balanceDueAtUtc)
        {
            return new TourBookingDepositQuote(
                AllowDeposit: true,
                DepositEligible: false,
                DepositIneligibleReason: TourBookingDepositQuote.ReasonBalanceDeadlinePassed,
                DepositPercent: depositPercent,
                BalanceDueDaysBeforeDeparture: dueDays,
                BalanceDueAtUtc: balanceDueAtUtc,
                DepositAmount: null,
                BalanceAmount: 0m);
        }

        if (balanceDueAtUtc - utcNow < MinLeadBeforeBalanceDeadline)
        {
            return new TourBookingDepositQuote(
                AllowDeposit: true,
                DepositEligible: false,
                DepositIneligibleReason: TourBookingDepositQuote.ReasonBalanceDeadlineTooSoon,
                DepositPercent: depositPercent,
                BalanceDueDaysBeforeDeparture: dueDays,
                BalanceDueAtUtc: balanceDueAtUtc,
                DepositAmount: null,
                BalanceAmount: 0m);
        }

        decimal depositAmount = decimal.Round(totalAmount * depositPercent / 100m, 0, MidpointRounding.AwayFromZero);
        decimal balanceAmount = totalAmount - depositAmount;
        if (totalAmount <= 0m || depositAmount <= 0m || balanceAmount <= 0m)
        {
            return new TourBookingDepositQuote(
                AllowDeposit: true,
                DepositEligible: false,
                DepositIneligibleReason: TourBookingDepositQuote.ReasonZeroOrMinimalTotal,
                DepositPercent: depositPercent,
                BalanceDueDaysBeforeDeparture: dueDays,
                BalanceDueAtUtc: balanceDueAtUtc,
                DepositAmount: null,
                BalanceAmount: 0m);
        }

        return new TourBookingDepositQuote(
            AllowDeposit: true,
            DepositEligible: true,
            DepositIneligibleReason: null,
            DepositPercent: depositPercent,
            BalanceDueDaysBeforeDeparture: dueDays,
            BalanceDueAtUtc: balanceDueAtUtc,
            DepositAmount: depositAmount,
            BalanceAmount: balanceAmount);
    }

    public static DateTimeOffset ComputeInitialPaymentExpiresAt(
        DateTimeOffset nowUtc,
        TimeSpan paymentExpiry,
        DateTimeOffset bookingCutoffAtUtc,
        BookingPaymentPlan paymentPlan,
        DateTimeOffset? balanceDueAtUtc)
    {
        DateTimeOffset expiresAt = nowUtc.ToUniversalTime().Add(paymentExpiry);
        DateTimeOffset cutoff = bookingCutoffAtUtc.ToUniversalTime();
        if (cutoff < expiresAt)
            expiresAt = cutoff;

        if (paymentPlan == BookingPaymentPlan.Deposit && balanceDueAtUtc.HasValue)
        {
            DateTimeOffset balanceDue = balanceDueAtUtc.Value.ToUniversalTime();
            if (balanceDue < expiresAt)
                expiresAt = balanceDue;
        }

        return expiresAt;
    }
}