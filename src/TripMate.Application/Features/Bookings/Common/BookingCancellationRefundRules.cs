using TripMate.Application.Features.Bookings.Cancel;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Bookings.Common;

public readonly record struct BookingCancellationRefundDecision(decimal RefundAmount, string? ErrorCode, string? ErrorMessage);

public static class BookingCancellationRefundRules
{
    /// <summary>
    /// Full cancellation. The refund base is what is still paid for the participants who remain:
    /// PaidAmount less the shares already released by BR-158 partial cancellations, so a later
    /// full cancellation never refunds a cancelled participant twice. Callers must load
    /// <see cref="Booking.Participants"/> for that subtraction to apply.
    /// </summary>
    public static BookingCancellationRefundDecision Evaluate(Booking booking, bool isTraveler, DateTimeOffset nowUtc,
        bool confirmed, PaymentTransaction? successfulPayment)
    {
        if (booking.Status == BookingStatus.PendingPayment) return new(0m, null, null);

        // Refund base is the amount actually paid so far (DepositAmount while DepositPaid,
        // TotalAmount once Confirmed/Paid). Falls back to TotalAmount for legacy test fixtures
        // constructed before PaidAmount existed.
        decimal paidBase = booking.Status == BookingStatus.DepositPaid
            ? booking.PaidAmount
            : (booking.PaidAmount > 0m ? booking.PaidAmount : booking.TotalAmount);
        paidBase = Math.Max(0m, paidBase - booking.CancelledParticipantsPaidShare);

        if (!isTraveler) return new(paidBase, null, null);
        return ApplyTravelerPolicy(booking, nowUtc, confirmed, paidBase);
    }

    /// <summary>
    /// BR-158: refund for a partial cancellation is the BR-135 percentage applied to the PaidAmount
    /// share of the cancelled participants only.
    /// </summary>
    public static BookingCancellationRefundDecision EvaluatePartial(Booking booking, DateTimeOffset nowUtc,
        bool confirmed, decimal cancelledPaidShare) =>
        ApplyTravelerPolicy(booking, nowUtc, confirmed, cancelledPaidShare);

    private static BookingCancellationRefundDecision ApplyTravelerPolicy(Booking booking, DateTimeOffset nowUtc,
        bool confirmed, decimal refundBase)
    {
        if (nowUtc.ToUniversalTime() >= booking.TourSchedule!.StartAtUtc.ToUniversalTime())
        {
            // Once the tour has started the Traveler is a no-show or already travelling; a problem
            // during the trip is handled as a post-trip complaint (UC-69), not a cancellation.
            return new(0m, BookingCancellationErrorCodes.WindowClosed,
                "Tour đã khởi hành nên không thể hủy đơn. Nếu gặp sự cố trong chuyến đi, hãy gửi khiếu nại sau chuyến.");
        }

        if (!TravelerCancellationPolicy.TryParse(booking.CancellationPolicySnapshot, out var policy))
        {
            return new(0m, BookingCancellationErrorCodes.PolicyUnavailable,
                "The booking cancellation policy is unavailable.");
        }

        // BR-157 (the "paid within the last 24h always refunds in full" rule) was retired by the
        // owner decision of 11/11/2026 — only the BR-135 tier (days before departure) decides the
        // refund amount now, regardless of how recently the booking was paid.
        decimal? percent = policy!.RefundPercent(nowUtc, booking.TourSchedule!.StartAtUtc);
        if (percent is null)
        {
            return new(0m, BookingCancellationErrorCodes.WindowClosed,
                "Bookings cannot be cancelled less than 24 hours before departure.");
        }

        if (percent == 0m && !confirmed)
        {
            return new(0m, BookingCancellationErrorCodes.ConfirmationRequired,
                "Cancelling this close to departure refunds nothing. Confirm the cancellation to continue.");
        }

        return new(decimal.Round(refundBase * percent.Value / 100m, 2, MidpointRounding.AwayFromZero), null, null);
    }
}

/// <summary>Real-world guard for BR-158: a child or infant never travels without an adult.</summary>
public static class PartialCancellationGuard
{
    public const string NoAdultLeftMessage =
        "Trẻ em và em bé cần có ít nhất một người lớn đi cùng. Hãy giữ lại một người lớn hoặc hủy toàn bộ đơn.";

    public static bool LeavesMinorsWithoutAdult(Booking booking, IReadOnlyCollection<long> cancelledIds)
    {
        var remaining = booking.GetActiveParticipants().Where(p => !cancelledIds.Contains(p.Id)).ToList();
        return remaining.Count > 0 && remaining.All(p => p.ParticipantType != ParticipantType.Adult);
    }
}

/// <summary>
/// BR-158 share of the booking PaidAmount owned by each participant: PaidAmount × seat list price ÷
/// list price of every seat ever on the booking (cancelled ones included, so shares never move),
/// rounded down to whole VND. The voucher discount is therefore spread pro rata. Falls back to the
/// schedule's current effective price for legacy rows without a snapshot, and to equal shares when
/// every price is zero.
/// </summary>
public static class ParticipantPaidShares
{
    public static IReadOnlyDictionary<long, decimal> Compute(Booking booking, IEnumerable<long> participantIds)
    {
        ArgumentNullException.ThrowIfNull(booking);
        var all = booking.Participants.ToList();
        if (all.Count == 0)
            return new Dictionary<long, decimal>();

        decimal paid = booking.PaidAmount > 0m ? booking.PaidAmount : booking.TotalAmount;
        var prices = all.ToDictionary(p => p.Id, p => PriceOf(booking, p));
        decimal totalList = prices.Values.Sum();

        var shares = new Dictionary<long, decimal>();
        foreach (long id in participantIds.Distinct())
        {
            if (!prices.TryGetValue(id, out decimal price))
                continue;
            decimal share = totalList > 0m ? paid * price / totalList : paid / all.Count;
            shares[id] = decimal.Floor(share);
        }

        return shares;
    }

    private static decimal PriceOf(Booking booking, BookingParticipant participant) =>
        participant.ListPrice
        ?? booking.TourSchedule?.GetEffectivePrice(participant.ParticipantType, booking.TourSchedule.Tour?.BasePrice ?? 0m)
        ?? 0m;
}
