using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Traveler.Bookings.Contracts;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Quote;

public sealed record QuoteParticipantCounts(int Adult, int Child, int Infant)
{
    public int Total => Adult + Child + Infant;
}

public sealed record QuoteTourBookingQuery(
    string TourScheduleId,
    QuoteParticipantCounts ParticipantCounts,
    string? VoucherCode,
    BookingPaymentPlan? PaymentPlan = null) : IRequest<Result<QuoteTourBookingResponse>>;

public sealed record QuotePriceBreakdownLine(
    ParticipantType ParticipantType, int Quantity, decimal UnitPrice, decimal LineAmount);

public sealed record QuoteAppliedVoucher(string Code);
public sealed record QuoteAvailableVoucher(string Code, string Name, decimal DiscountAmount);

public sealed record QuoteTourBookingResponse(
    string TourId,
    string TourScheduleId,
    string Currency,
    QuoteParticipantCounts ParticipantCounts,
    IReadOnlyList<QuotePriceBreakdownLine> PriceBreakdown,
    decimal SubtotalAmount,
    decimal DiscountAmount,
    decimal TotalAmount,
    int RemainingSlots,
    QuoteAppliedVoucher? AppliedVoucher,
    bool AllowDeposit = false,
    bool DepositEligible = false,
    string? DepositIneligibleReason = null,
    decimal? DepositPercent = null,
    int? BalanceDueDaysBeforeDeparture = null,
    DateTimeOffset? BalanceDueAtUtc = null,
    string SelectedPaymentPlan = nameof(BookingPaymentPlan.Full),
    decimal AmountDueNow = 0m,
    decimal? DepositAmount = null,
    decimal BalanceAmount = 0m,
    IReadOnlyList<QuoteAvailableVoucher>? AvailableVouchers = null,
    BookingContractPreview? Contract = null);