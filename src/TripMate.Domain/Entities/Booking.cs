using TripMate.Domain.Common;
using TripMate.Domain.Enums;

namespace TripMate.Domain.Entities;

/// <summary>
/// Read/write model for commerce.Bookings. UC-27 owns quote and creation of a PendingPayment
/// booking; UC-28 confirms payment, UC-41/42 own cancellation/refund, UC-43 owns check-in.
/// The table has no per-participant-type price columns, so UnitPrice stores the schedule's
/// effective Adult price as a reference/display value only. SubtotalAmount is never persisted —
/// callers derive it as TotalAmount + DiscountAmount, since both are stored.
/// </summary>
public class Booking : BaseEntity
{
    public const int BookingCodeMaxLength = 30;
    public const int CancelReasonMaxLength = 300;
    public const int PolicySnapshotMaxLength = 500;
    public const string BalanceOverdueCancelReason = "BALANCE_PAYMENT_OVERDUE";
    public const byte BalanceReminderNone = 0;
    public const byte BalanceReminderThreeDays = 1;
    public const byte BalanceReminderOneDay = 2;
    // BR-135 (owner decision 11/11/2026): >14 days 100%, 10-14 days 50%, under 10 days 0% (fixed,
    // not configurable — see TravelerCancellationPolicy's v3 handling). Applies to bookings
    // created from the cutover date onward; existing bookings keep their own stored v1/v2
    // snapshot untouched (BR-107).
    public const string DefaultCancellationPolicySnapshot =
        "{\"version\":3,\"atLeastSevenDaysPercent\":100,\"threeToSevenDaysPercent\":50,\"oneToThreeDaysPercent\":0}";

    private readonly List<BookingParticipant> _participants = [];
    private readonly List<Ticket> _tickets = [];

    private Booking()
    {
    }

    public string BookingCode { get; private set; } = string.Empty;

    public long TravelerUserId { get; private set; }

    public long TourScheduleId { get; private set; }

    public TourSchedule TourSchedule { get; private set; } = null!;

    public long? VoucherId { get; private set; }

    public int Quantity { get; private set; }

    public decimal UnitPrice { get; private set; }

    public decimal DiscountAmount { get; private set; }

    public decimal TotalAmount { get; private set; }

    public BookingStatus Status { get; private set; }

    public PaymentStatus PaymentStatus { get; private set; }

    public DateTimeOffset BookedAtUtc { get; private set; }

    public DateTimeOffset? PaymentExpiresAtUtc { get; private set; }

    public DateTimeOffset? CancelledAtUtc { get; private set; }

    public string? CancelReason { get; private set; }

    public string CancellationPolicySnapshot { get; private set; } = DefaultCancellationPolicySnapshot;

    public DateTimeOffset? EmergencyNoticeAcknowledgedAtUtc { get; private set; }

    public PaymentFlow PaymentFlow { get; private set; } = PaymentFlow.PlatformCollectedLegacy;

    public BookingPaymentPlan PaymentPlan { get; private set; } = BookingPaymentPlan.Full;

    public decimal? DepositPercentSnapshot { get; private set; }

    public decimal? DepositAmount { get; private set; }

    public decimal BalanceAmount { get; private set; }

    public decimal PaidAmount { get; private set; }

    public DateTimeOffset? BalanceDueAtUtc { get; private set; }

    public byte BalanceReminderStage { get; private set; }

    public IReadOnlyCollection<BookingParticipant> Participants => _participants.AsReadOnly();

    public IReadOnlyCollection<Ticket> Tickets => _tickets.AsReadOnly();

    /// <summary>Subtotal before voucher discount, derived from the two persisted amounts.</summary>
    public decimal SubtotalAmount => TotalAmount + DiscountAmount;

    /// <summary>Participants still travelling (not cancelled individually under BR-158).</summary>
    public IEnumerable<BookingParticipant> GetActiveParticipants() => _participants.Where(p => !p.IsCancelled);

    /// <summary>Sum of the PaidAmount shares already released by partial cancellations (BR-158).</summary>
    public decimal CancelledParticipantsPaidShare =>
        _participants.Where(p => p.IsCancelled).Sum(p => p.CancelledPaidShare ?? 0m);

    /// <summary>Unpaid amount remaining on this booking.</summary>
    public decimal RemainingBalanceAmount => Math.Max(0m, TotalAmount - PaidAmount);

    public static Booking Create(long travelerUserId, long tourScheduleId, int quantity,
        decimal totalAmount, BookingStatus status, PaymentStatus paymentStatus,
        string? cancellationPolicySnapshot = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(travelerUserId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tourScheduleId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentOutOfRangeException.ThrowIfNegative(totalAmount);
        string snapshot = cancellationPolicySnapshot ?? DefaultCancellationPolicySnapshot;
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshot);
        if (snapshot.Length > PolicySnapshotMaxLength)
            throw new ArgumentOutOfRangeException(nameof(cancellationPolicySnapshot));

        decimal initialPaid = paymentStatus is PaymentStatus.Paid
            or PaymentStatus.Refunded
            or PaymentStatus.PartiallyRefunded
            ? totalAmount
            : 0m;

        return new Booking
        {
            TravelerUserId = travelerUserId,
            TourScheduleId = tourScheduleId,
            Quantity = quantity,
            TotalAmount = totalAmount,
            PaidAmount = initialPaid,
            Status = status,
            PaymentStatus = paymentStatus,
            CancellationPolicySnapshot = snapshot,
        };
    }

    public static Booking Restore(long id, long travelerUserId, long tourScheduleId, int quantity,
        decimal totalAmount, BookingStatus status, PaymentStatus paymentStatus,
        string cancellationPolicySnapshot)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(travelerUserId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tourScheduleId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentOutOfRangeException.ThrowIfNegative(totalAmount);
        ArgumentException.ThrowIfNullOrWhiteSpace(cancellationPolicySnapshot);
        if (cancellationPolicySnapshot.Length > PolicySnapshotMaxLength)
            throw new ArgumentOutOfRangeException(nameof(cancellationPolicySnapshot));

        decimal initialPaid = paymentStatus is PaymentStatus.Paid
            or PaymentStatus.Refunded
            or PaymentStatus.PartiallyRefunded
            ? totalAmount
            : 0m;

        return new Booking
        {
            Id = id,
            TravelerUserId = travelerUserId,
            TourScheduleId = tourScheduleId,
            Quantity = quantity,
            TotalAmount = totalAmount,
            PaidAmount = initialPaid,
            Status = status,
            PaymentStatus = paymentStatus,
            CancellationPolicySnapshot = cancellationPolicySnapshot,
        };
    }

    public static Booking Create(string bookingCode, long travelerUserId, long tourScheduleId,
        long? voucherId, decimal unitPrice, decimal discountAmount, decimal totalAmount,
        IReadOnlyCollection<BookingParticipant> participants, DateTimeOffset bookedAtUtc,
        DateTimeOffset paymentExpiresAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookingCode);
        var normalizedCode = bookingCode.Trim();
        if (normalizedCode.Length > BookingCodeMaxLength)
            throw new ArgumentOutOfRangeException(nameof(bookingCode));
        if (travelerUserId <= 0) throw new ArgumentOutOfRangeException(nameof(travelerUserId));
        if (tourScheduleId <= 0) throw new ArgumentOutOfRangeException(nameof(tourScheduleId));
        if (unitPrice < 0 || discountAmount < 0 || totalAmount < 0)
            throw new ArgumentOutOfRangeException(nameof(totalAmount));
        ArgumentNullException.ThrowIfNull(participants);
        if (participants.Count == 0)
            throw new ArgumentException("At least one participant is required.", nameof(participants));
        if (paymentExpiresAtUtc <= bookedAtUtc)
            throw new ArgumentOutOfRangeException(nameof(paymentExpiresAtUtc));

        var booking = new Booking
        {
            BookingCode = normalizedCode,
            TravelerUserId = travelerUserId,
            TourScheduleId = tourScheduleId,
            VoucherId = voucherId,
            Quantity = participants.Count,
            UnitPrice = unitPrice,
            DiscountAmount = discountAmount,
            TotalAmount = totalAmount,
            Status = BookingStatus.PendingPayment,
            PaymentStatus = PaymentStatus.Unpaid,
            BookedAtUtc = bookedAtUtc.ToUniversalTime(),
            PaymentExpiresAtUtc = paymentExpiresAtUtc.ToUniversalTime(),
        };
        foreach (var participant in participants)
        {
            participant.AttachTo(booking);
            booking._participants.Add(participant);
        }

        return booking;
    }

    /// <summary>
    /// Stamps the payment routing model at booking creation time. Only valid while the booking
    /// is still PendingPayment/Unpaid — the flow is immutable after the first payment attempt.
    /// </summary>
    public void StampPaymentFlow(PaymentFlow flow)
    {
        if (Status != BookingStatus.PendingPayment || PaymentStatus != PaymentStatus.Unpaid)
            throw new InvalidOperationException("PaymentFlow can only be set on a PendingPayment/Unpaid booking.");
        PaymentFlow = flow;
    }

    public bool IsPaymentDeadlineReached(DateTimeOffset nowUtc) =>
        PaymentExpiresAtUtc is { } deadline && deadline <= nowUtc;

    public bool IsBalanceDeadlineReached(DateTimeOffset nowUtc) =>
        BalanceDueAtUtc is { } due && due <= nowUtc.ToUniversalTime();

    /// <summary>
    /// Moves an unpaid booking out of its soft-reservation state at its server-owned payment
    /// deadline. The caller releases the same number of seats from its schedule in
    /// the same transaction. Repeating the operation is intentionally a no-op.
    /// </summary>
    public bool ExpirePendingPayment(DateTimeOffset nowUtc)
    {
        if (Status != BookingStatus.PendingPayment || !IsPaymentDeadlineReached(nowUtc))
        {
            return false;
        }

        Status = BookingStatus.Expired;
        return true;
    }

    /// <summary>
    /// Configures this PendingPayment/Unpaid booking for two-installment deposit + balance payment.
    /// </summary>
    public void ConfigureDepositPlan(
        decimal depositPercent,
        decimal depositAmount,
        decimal balanceAmount,
        DateTimeOffset balanceDueAtUtc)
    {
        if (Status != BookingStatus.PendingPayment || PaymentStatus != PaymentStatus.Unpaid)
            throw new InvalidOperationException("Deposit plan can only be configured on a PendingPayment/Unpaid booking.");
        if (depositPercent < Tour.MinDepositPercent || depositPercent > Tour.MaxDepositPercent)
            throw new ArgumentOutOfRangeException(nameof(depositPercent));
        if (depositAmount <= 0m || balanceAmount <= 0m || depositAmount + balanceAmount != TotalAmount)
            throw new ArgumentOutOfRangeException(nameof(depositAmount), "Deposit and balance must be positive and sum to TotalAmount.");

        PaymentPlan = BookingPaymentPlan.Deposit;
        DepositPercentSnapshot = depositPercent;
        DepositAmount = depositAmount;
        BalanceAmount = balanceAmount;
        BalanceDueAtUtc = balanceDueAtUtc.ToUniversalTime();
    }

    /// <summary>
    /// Atomically marks an eligible booking as Confirmed and Paid upon verified payment success.
    /// Returns true if the status changed; returns false if already Paid or if ineligible (e.g. Expired/Cancelled).
    /// </summary>
    public bool MarkPaid(DateTimeOffset nowUtc)
    {
        if (Status == BookingStatus.Confirmed && PaymentStatus == PaymentStatus.Paid)
            return false;

        if (Status != BookingStatus.PendingPayment)
            return false;

        if (IsPaymentDeadlineReached(nowUtc))
        {
            Status = BookingStatus.Expired;
            return false;
        }

        Status = BookingStatus.Confirmed;
        PaymentStatus = PaymentStatus.Paid;
        PaidAmount = TotalAmount;
        return true;
    }

    /// <summary>
    /// Atomically marks a deposit-plan booking as DepositPaid after verified deposit payment success.
    /// Does not issue a ticket or confirm full settlement.
    /// </summary>
    public bool MarkDepositPaid(decimal amount, DateTimeOffset nowUtc)
    {
        if (Status == BookingStatus.DepositPaid && PaymentStatus == PaymentStatus.DepositPaid)
            return false;

        if (Status != BookingStatus.PendingPayment || PaymentPlan != BookingPaymentPlan.Deposit)
            return false;

        if (IsPaymentDeadlineReached(nowUtc))
        {
            Status = BookingStatus.Expired;
            return false;
        }

        if (BalanceDueAtUtc is { } balanceDue && nowUtc.ToUniversalTime() >= balanceDue)
        {
            Status = BookingStatus.Expired;
            return false;
        }

        if (!DepositAmount.HasValue || amount != DepositAmount.Value)
            return false;

        Status = BookingStatus.DepositPaid;
        PaymentStatus = PaymentStatus.DepositPaid;
        PaidAmount = amount;
        PaymentExpiresAtUtc = null;
        return true;
    }

    /// <summary>
    /// Atomically settles the remaining balance of a DepositPaid booking, transitioning it to Confirmed/Paid.
    /// </summary>
    public bool MarkBalancePaid(decimal amount, DateTimeOffset nowUtc)
    {
        if (Status == BookingStatus.Confirmed && PaymentStatus == PaymentStatus.Paid)
            return false;

        if (Status != BookingStatus.DepositPaid || PaymentStatus != PaymentStatus.DepositPaid)
            return false;

        if (IsBalanceDeadlineReached(nowUtc))
            return false;

        if (amount != BalanceAmount || amount <= 0m)
            return false;

        Status = BookingStatus.Confirmed;
        PaymentStatus = PaymentStatus.Paid;
        PaidAmount = DepositAmount.GetValueOrDefault() + amount;
        return true;
    }

    /// <summary>
    /// Cancels a DepositPaid booking whose balance settlement deadline has elapsed and forfeits the deposit.
    /// </summary>
    public bool ForfeitDepositOnOverdue(DateTimeOffset nowUtc)
    {
        DateTimeOffset now = nowUtc.ToUniversalTime();
        if (Status != BookingStatus.DepositPaid || BalanceDueAtUtc is not { } due || due > now)
            return false;

        Status = BookingStatus.Cancelled;
        PaymentStatus = PaymentStatus.DepositForfeited;
        CancelledAtUtc = now;
        CancelReason = BalanceOverdueCancelReason;
        return true;
    }

    public bool MarkBalanceReminderSent(byte stage)
    {
        if (stage <= BalanceReminderStage || stage > BalanceReminderOneDay)
            return false;

        BalanceReminderStage = stage;
        return true;
    }

    /// <summary>
    /// UC-29: issues the booking's single e-ticket once a verified payment has confirmed it.
    /// Only a persisted booking can hold a ticket, because the ticket code is derived from its id.
    /// Returns false when the booking is not Confirmed and Paid or already holds a ticket.
    /// </summary>
    public bool IssueTicket(DateTimeOffset nowUtc)
    {
        if (Id <= 0)
            throw new InvalidOperationException("A ticket can be issued only for a persisted booking.");

        if (Status != BookingStatus.Confirmed || PaymentStatus != PaymentStatus.Paid || _tickets.Count > 0)
            return false;

        _tickets.Add(Ticket.IssueFor(this, nowUtc));
        return true;
    }

    public void Cancel(DateTimeOffset cancelledAtUtc, string? reason)
    {
        if (Status is not (BookingStatus.PendingPayment or BookingStatus.DepositPaid or BookingStatus.Confirmed))
            throw new InvalidOperationException("Only pending, deposit-paid, or confirmed bookings can be cancelled.");
        if (reason?.Length > CancelReasonMaxLength)
            throw new ArgumentOutOfRangeException(nameof(reason));

        Status = BookingStatus.Cancelled;
        CancelledAtUtc = cancelledAtUtc.ToUniversalTime();
        CancelReason = reason;
    }

    /// <summary>
    /// BR-158: cancels some participants of a fully paid group booking. Their seats leave
    /// <see cref="Quantity"/>, each records the PaidAmount share it releases, and the rest of the
    /// booking (status, ticket, payment) is unchanged. At least one participant must remain;
    /// cancelling everyone is a full cancellation.
    /// </summary>
    public void CancelParticipants(IReadOnlyDictionary<long, decimal> paidSharesByParticipantId,
        long operationId, DateTimeOffset cancelledAtUtc)
    {
        ArgumentNullException.ThrowIfNull(paidSharesByParticipantId);
        if (Status != BookingStatus.Confirmed || PaymentStatus != PaymentStatus.Paid)
            throw new InvalidOperationException("Only a fully paid, confirmed booking can be partly cancelled.");
        if (paidSharesByParticipantId.Count == 0)
            throw new ArgumentException("At least one participant is required.", nameof(paidSharesByParticipantId));

        var selected = _participants.Where(p => paidSharesByParticipantId.ContainsKey(p.Id)).ToList();
        if (selected.Count != paidSharesByParticipantId.Count || selected.Any(p => p.IsCancelled))
            throw new InvalidOperationException("Every selected participant must be an active participant of this booking.");
        if (selected.Count >= GetActiveParticipants().Count() || selected.Count >= Quantity)
            throw new InvalidOperationException("At least one participant must remain on the booking.");

        foreach (var participant in selected)
            participant.MarkCancelled(cancelledAtUtc, paidSharesByParticipantId[participant.Id], operationId);
        Quantity -= selected.Count;
    }

    /// <summary>
    /// Tour Completion Service (SRS 2.2.x, "sets a booking to Completed after the tour ends"):
    /// a Confirmed booking becomes Completed once its departure has ended. Cancelled, Expired,
    /// Interrupted and unpaid bookings never complete. Returns false when nothing changed so the
    /// sweep stays idempotent.
    /// </summary>
    public bool MarkCompleted(DateTimeOffset departureEndAtUtc, DateTimeOffset nowUtc)
    {
        if (Status != BookingStatus.Confirmed || nowUtc.ToUniversalTime() < departureEndAtUtc.ToUniversalTime())
            return false;

        Status = BookingStatus.Completed;
        return true;
    }

    public void Interrupt(DateTimeOffset interruptedAtUtc, string reason)
    {
        if (Status is not (BookingStatus.PendingPayment or BookingStatus.DepositPaid or BookingStatus.Confirmed))
            throw new InvalidOperationException("Only a pending, deposit-paid, or confirmed booking can be interrupted.");
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (reason.Trim().Length > CancelReasonMaxLength)
            throw new ArgumentOutOfRangeException(nameof(reason));

        Status = BookingStatus.Interrupted;
        CancelledAtUtc = interruptedAtUtc.ToUniversalTime();
        CancelReason = reason.Trim();
    }

    public void ApplyRefund(decimal cumulativeRefundAmount)
    {
        if (Status is BookingStatus.Confirmed or BookingStatus.Completed)
        {
            // BR-158 partial cancellation (or an accepted complaint): the booking keeps travelling,
            // so its ticket, check-in and settlement still see it as Paid. The refund itself is
            // tracked on payment.Refunds / DirectRefundCases.
            decimal activeCap = PaidAmount > 0m ? PaidAmount : TotalAmount;
            if (cumulativeRefundAmount < 0 || cumulativeRefundAmount > activeCap)
                throw new ArgumentOutOfRangeException(nameof(cumulativeRefundAmount));
            return;
        }

        if (Status != BookingStatus.Cancelled)
            throw new InvalidOperationException("Only a cancelled booking can receive a refund.");

        decimal paidCap = PaidAmount > 0m ? PaidAmount : TotalAmount;
        if (cumulativeRefundAmount < 0 || cumulativeRefundAmount > paidCap)
            throw new ArgumentOutOfRangeException(nameof(cumulativeRefundAmount));

        PaymentStatus = cumulativeRefundAmount == 0m
            ? (PaymentStatus is PaymentStatus.DepositPaid or PaymentStatus.DepositForfeited
                ? PaymentStatus
                : PaymentStatus.Paid)
            : cumulativeRefundAmount == paidCap
                ? PaymentStatus.Refunded
                : PaymentStatus.PartiallyRefunded;
    }

    public bool AcknowledgeEmergencyNotice(DateTimeOffset acknowledgedAtUtc)
    {
        if (EmergencyNoticeAcknowledgedAtUtc.HasValue)
        {
            return false;
        }

        EmergencyNoticeAcknowledgedAtUtc = acknowledgedAtUtc.ToUniversalTime();
        return true;
    }

    /// <summary>BK-yyyyMMdd-NNNNN, e.g. BK-20261017-00001. Sequence is per-day, assigned by the caller.</summary>
    public static string GenerateCode(DateTimeOffset nowUtc, int dailySequence)
    {
        if (dailySequence is <= 0 or > 99_999)
            throw new ArgumentOutOfRangeException(nameof(dailySequence));
        return $"BK-{nowUtc.ToUniversalTime():yyyyMMdd}-{dailySequence:D5}";
    }
}