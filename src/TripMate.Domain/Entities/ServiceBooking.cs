using TripMate.Domain.Common;

namespace TripMate.Domain.Entities;

/// <summary>
/// Read model for commercial.ServiceBookings. UC-63 uses the persisted commission amount as the
/// platform-recognized amount for a fulfilled partner service booking.
/// </summary>
public sealed partial class ServiceBooking : BaseEntity
{
    public const string PendingConfirmation = "PendingConfirmation";
    public const string Confirmed = "Confirmed";
    public const string Rejected = "Rejected";
    public const string Expired = "Expired";
    public const string Completed = "Completed";
    public const string NoShow = "NoShow";
    public const string Cancelled = "Cancelled";
    // TM-231 spec §4: a prepaid request waits for payment after the provider accepts it.
    public const string AwaitingPayment = "AwaitingPayment";
    public const string PaymentExpired = "PaymentExpired";
    public const string PaymentStatusUnpaid = "Unpaid";
    public const string PaymentStatusDepositPaid = "DepositPaid";
    public const string PaymentStatusPaid = "Paid";
    public const string RefundStatusNone = "None";
    public const string RefundStatusPending = "Pending";
    public const string RefundStatusCompleted = "Completed";
    public const string CancelledByTraveler = "Traveler";
    public const string CancelledByProvider = "Provider";
    public const string CancelledBySystem = "System";
    /// <summary>payOS minimum order amount (spec §12, NOT_VERIFIED against payOS docs until task C0).</summary>
    public const decimal MinimumOnlineAmountVnd = 2_000m;
    public static readonly TimeSpan PaymentWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan MinimumPaymentWindow = TimeSpan.FromMinutes(30);
    // TM-231 SB-02: hotel stays use Vietnam calendar dates with fixed check-in/check-out times.
    public static readonly TimeOnly HotelCheckInTime = new(14, 0);
    public static readonly TimeOnly HotelCheckOutTime = new(12, 0);
    public const int MaxHotelNights = 30;
    public const int RejectionReasonMaxLength = 1000;
    public const int CancellationReasonMaxLength = 1000;
    public const int RefundReferenceMaxLength = 100;
    // TM-231 spec P5, §12.4 D2: refund tiers by notice before the start.
    public static readonly TimeSpan FullRefundNotice = TimeSpan.FromHours(48);
    public static readonly TimeSpan HalfRefundNotice = TimeSpan.FromHours(24);
    public const int FullRefundPercent = 100;
    public const int HalfRefundPercent = 50;
    public const int ServiceOptionMaxLength = 200;
    public const int SpecialRequestMaxLength = 1000;
    public const decimal MaximumAmount = 9999999999.99m;
    public static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public long TravelerUserId { get; private set; }
    public long ServiceId { get; private set; }
    public CommercialService Service { get; private set; } = null!;
    public DateTimeOffset StartAtUtc { get; private set; }
    public DateTimeOffset? EndAtUtc { get; private set; }
    public int Quantity { get; private set; }
    public decimal TotalPrice { get; private set; }
    public decimal? CommissionAmount { get; private set; }
    public string Status { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? RequestSubmittedAtUtc { get; private set; }
    public decimal? ActualAmount { get; private set; }
    public string? RejectionReason { get; private set; }
    public long? RespondedByUserId { get; private set; }
    public DateTimeOffset? RespondedAtUtc { get; private set; }
    public long? OutcomeByUserId { get; private set; }
    public DateTimeOffset? OutcomeAtUtc { get; private set; }
    public bool IsAutoCompleted { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public long? ItineraryId { get; private set; }
    public string? ServiceOption { get; private set; }
    public string? SpecialRequest { get; private set; }
    public Guid? SubmitKey { get; private set; }
    public string? SubmitHash { get; private set; }
    public string? ContactName { get; private set; }
    public string? ContactPhone { get; private set; }
    public string? ContactEmail { get; private set; }
    public long? CommissionStatementId { get; private set; }
    public ServiceCommissionStatement? CommissionStatement { get; private set; }

    // TM-231 snapshot (SB-04) and payment / cancellation / refund state.
    public string PaymentPolicy { get; private set; } = CommercialService.PaymentPolicyPayAtVenue;
    public int? DepositPercent { get; private set; }
    public decimal AmountDueOnline { get; private set; }
    public decimal AmountPaid { get; private set; }
    public string PaymentStatus { get; private set; } = PaymentStatusUnpaid;
    public DateTimeOffset? PaymentDeadlineUtc { get; private set; }
    public DateTimeOffset? PaidAtUtc { get; private set; }
    public string? CancelledBy { get; private set; }
    public string? CancellationReason { get; private set; }
    public DateTimeOffset? CancelledAtUtc { get; private set; }
    public string RefundStatus { get; private set; } = RefundStatusNone;
    public decimal RefundAmount { get; private set; }
    public string? RefundReference { get; private set; }
    public DateTimeOffset? RefundedAtUtc { get; private set; }
    public long? OfferId { get; private set; }

    /// <summary>
    /// A rejection can come with another start the provider can serve (e.g. a later table). It lives in the service
    /// record (no schema change). The traveler may accept it while it is valid; it is never applied to this booking,
    /// a new booking is made at the current price the traveler saw and confirmed.
    /// </summary>
    public DateTimeOffset? SuggestedStartAtUtc => ReadUse()?.Suggested;
    public static readonly TimeSpan SuggestionValidity = TimeSpan.FromHours(24);

    /// <summary>
    /// Until when the suggestion can be accepted: 24 hours after the rejection, and no later than the payment window
    /// before the suggested start (so a prepaid booking can still be paid).
    /// </summary>
    public DateTimeOffset? SuggestionValidUntilUtc => SuggestedStartAtUtc is DateTimeOffset start && RespondedAtUtc is DateTimeOffset at
        ? (at + SuggestionValidity < start - MinimumPaymentWindow ? at + SuggestionValidity : start - MinimumPaymentWindow)
        : null;

    public bool HasOpenSuggestion(DateTimeOffset nowUtc) =>
        Status == Rejected && SuggestionValidUntilUtc is DateTimeOffset until && nowUtc < until;

    /// <summary>Attaches another start to a rejection just recorded. It must lie in the future and differ from the request.</summary>
    public bool TrySuggest(DateTimeOffset suggestedStartUtc, DateTimeOffset nowUtc)
    {
        var start = suggestedStartUtc.ToUniversalTime();
        var use = ReadUse();
        if (use == null || Status != Rejected || use.Suggested != null || start - MinimumPaymentWindow <= nowUtc
            || start == StartAtUtc) return false;
        FulfilmentJson = System.Text.Json.JsonSerializer.Serialize(use with { Suggested = start });
        return true;
    }

    /// <summary>The traveler answered the suggestion (accepted into a new booking, or declined); it cannot be used again.</summary>
    public void CloseSuggestion()
    {
        if (ReadUse() is { Suggested: not null } use)
            FulfilmentJson = System.Text.Json.JsonSerializer.Serialize(use with { Suggested = null });
    }

    /// <summary>True when something must be paid online before the booking is confirmed.</summary>
    public bool RequiresOnlinePayment => AmountDueOnline > 0;

    // Restaurant table holds (PO to confirm; see artifacts/tripmate-services/AUDIT.md §4): a reservation without an end
    // time holds the table for two hours, the party may be seated up to an hour early, and a no-show can only be
    // recorded once the table was kept 15 minutes past the reserved time.
    public static readonly TimeSpan RestaurantDefaultDuration = TimeSpan.FromHours(2);
    public static readonly TimeSpan RestaurantEarlySeating = TimeSpan.FromHours(1);
    public static readonly TimeSpan RestaurantHoldTime = TimeSpan.FromMinutes(15);

    public DateOnly RequestedDate => DateOnly.FromDateTime(StartAtUtc.ToOffset(VietnamOffset).DateTime);
    /// <summary>The Vietnam date the service ends (the start date when no end was recorded).</summary>
    public DateOnly RequestedEndDate => VietnamDate(EndAtUtc ?? StartAtUtc);
    /// <summary>TM-253 (D4): a provider answers at the latest this long before the service starts.</summary>
    public static readonly TimeSpan ResponseLeadBeforeStart = TimeSpan.FromMinutes(30);
    /// <summary>TM-253 (D4): a traveler request must start at least this long after it is sent.</summary>
    public static readonly TimeSpan MinimumRequestLead = TimeSpan.FromHours(1);
    /// <summary>
    /// TM-253 (D4): min(submitted + 24 h, start − <see cref="ResponseLeadBeforeStart"/>), so a request for later today is
    /// never left waiting past its own start. The same instant drives accept/reject, pending cancellation and expiry.
    /// </summary>
    public DateTimeOffset? ResponseDeadlineUtc => RequestSubmittedAtUtc is not DateTimeOffset submitted ? null
        : Earliest(submitted.AddHours(24), StartAtUtc - ResponseLeadBeforeStart);

    private static DateTimeOffset Earliest(DateTimeOffset first, DateTimeOffset second) => first <= second ? first : second;
    // A completion is recorded, or defaulted, from the day after the service ends, so a rental or stay still in
    // progress is never closed (and billed for commission) early.
    public DateTimeOffset OutcomeAvailableAtUtc => VietnamMidnight(RequestedEndDate.AddDays(1));
    public DateTimeOffset AutoCompleteAtUtc => VietnamMidnight(RequestedEndDate.AddDays(4));
    /// <summary>
    /// When the provider may record a no-show: after the table hold, at the first hotel check-out,
    /// or at midnight following the scheduled pickup for other bookings.
    /// </summary>
    public DateTimeOffset NoShowAvailableAtUtc => ReadUse() switch
    {
        // The hold time stored with the reservation (the terms the traveler booked under).
        { Restaurant: true } use => StartAtUtc + TimeSpan.FromMinutes(use.HoldMinutes),
        // A hotel guest may arrive after midnight: the first night ends at check-out time the next day.
        { Vehicle: false } => VietnamDateAt(RequestedDate.AddDays(1), HotelCheckOutTime),
        _ => VietnamMidnight(RequestedDate.AddDays(1)),
    };

    /// <summary>
    /// The instant a held booking stops occupying capacity. A restaurant reservation without an end holds its table
    /// for <see cref="RestaurantDefaultDuration"/>; any other booking without an end holds only its exact start.
    /// </summary>
    public static DateTimeOffset OccupiedUntil(DateTimeOffset startAtUtc, DateTimeOffset? endAtUtc, string category) =>
        endAtUtc ?? (category == CommercialService.CategoryRestaurant
            ? startAtUtc + RestaurantDefaultDuration
            : startAtUtc.AddTicks(1));

    public static ServiceBooking CreatePendingRequest(long travelerUserId, long serviceId,
        DateTimeOffset startAtUtc, DateTimeOffset? endAtUtc, int quantity,
        decimal estimatedAmount, DateTimeOffset submittedAtUtc, long? itineraryId = null,
        string? serviceOption = null, string? specialRequest = null,
        string paymentPolicy = CommercialService.PaymentPolicyPayAtVenue, int? depositPercent = null)
    {
        if (travelerUserId <= 0 || serviceId <= 0 || quantity <= 0
            || estimatedAmount < 0 || estimatedAmount > MaximumAmount
            || decimal.Round(estimatedAmount, 2) != estimatedAmount || endAtUtc < startAtUtc
            || itineraryId <= 0 || serviceOption?.Length > ServiceOptionMaxLength
            || specialRequest?.Length > SpecialRequestMaxLength)
            throw new ArgumentException("The service booking request is invalid.");
        if (!CommercialService.IsValidPaymentPolicy(paymentPolicy, depositPercent))
            throw new ArgumentException("The payment policy snapshot is invalid.", nameof(paymentPolicy));

        var amountDueOnline = AmountDueOnlineFor(paymentPolicy, depositPercent, estimatedAmount);
        if (IsBelowOnlineMinimum(amountDueOnline))
            throw new ArgumentException("The amount due online is below the gateway minimum.", nameof(estimatedAmount));

        return new ServiceBooking
        {
            TravelerUserId = travelerUserId,
            ServiceId = serviceId,
            StartAtUtc = startAtUtc.ToUniversalTime(),
            EndAtUtc = endAtUtc?.ToUniversalTime(),
            Quantity = quantity,
            TotalPrice = estimatedAmount,
            CommissionAmount = 0,
            Status = PendingConfirmation,
            CreatedAtUtc = submittedAtUtc.ToUniversalTime(),
            RequestSubmittedAtUtc = submittedAtUtc.ToUniversalTime(),
            ItineraryId = itineraryId,
            ServiceOption = string.IsNullOrWhiteSpace(serviceOption) ? null : serviceOption.Trim(),
            SpecialRequest = string.IsNullOrWhiteSpace(specialRequest) ? null : specialRequest.Trim(),
            PaymentPolicy = paymentPolicy,
            DepositPercent = depositPercent,
            AmountDueOnline = amountDueOnline,
        };
    }

    /// <summary>Spec B4: Full = total, Deposit = floor(total·pct/100) in VND, PayAtVenue = 0.</summary>
    public static decimal AmountDueOnlineFor(string paymentPolicy, int? depositPercent, decimal totalPrice) =>
        paymentPolicy switch
        {
            CommercialService.PaymentPolicyFull => totalPrice,
            CommercialService.PaymentPolicyDeposit when depositPercent is int percent =>
                decimal.Floor(totalPrice * percent / 100m),
            _ => 0m,
        };

    /// <summary>Spec B4: 0 &lt; due &lt; <see cref="MinimumOnlineAmountVnd"/> cannot be paid through the gateway.</summary>
    public static bool IsBelowOnlineMinimum(decimal amountDueOnline) =>
        amountDueOnline > 0 && amountDueOnline < MinimumOnlineAmountVnd;

    /// <summary>Spec P4: the traveler pays before min(accept + 24h, start).</summary>
    public DateTimeOffset PaymentDeadlineFor(DateTimeOffset acceptedAtUtc)
    {
        var dayLater = acceptedAtUtc.ToUniversalTime() + PaymentWindow;
        return dayLater < StartAtUtc ? dayLater : StartAtUtc;
    }

    /// <summary>Spec B8: accepting a prepaid request needs at least <see cref="MinimumPaymentWindow"/> to pay.</summary>
    public bool HasPaymentWindow(DateTimeOffset nowUtc) => PaymentWindowAvailable(StartAtUtc, nowUtc);

    /// <summary>The same rule before the booking exists (an offer being accepted, spec §12.5 E3).</summary>
    public static bool PaymentWindowAvailable(DateTimeOffset startAtUtc, DateTimeOffset nowUtc)
    {
        var now = nowUtc.ToUniversalTime();
        var dayLater = now + PaymentWindow;
        var deadline = dayLater < startAtUtc ? dayLater : startAtUtc;
        return deadline - now >= MinimumPaymentWindow;
    }

    /// <summary>
    /// TM-231 SB-13, §12.5 E3–E4: the booking an accepted offer becomes. It is created already accepted by the offer's
    /// provider: <see cref="Confirmed"/> for pay-at-venue, otherwise <see cref="AwaitingPayment"/> for 24 hours (or until
    /// the start). The traveler's contact comes from the inquiry: an email goes to <see cref="ContactEmail"/>, a phone to
    /// <see cref="ContactPhone"/>. The offer price is frozen into <see cref="TotalPrice"/>. The caller checks the
    /// provider channel and that the offer is open.
    /// </summary>
    public static ServiceBooking CreateFromOffer(ServiceOffer offer, long travelerUserId, long? itineraryId,
        string? serviceOption, string? specialRequest, string contactName, string? contactPhone, string? contactEmail,
        string paymentPolicy, int? depositPercent, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(offer);
        if (offer.Id <= 0) throw new ArgumentException("The offer must be saved before it becomes a booking.", nameof(offer));
        if (string.IsNullOrWhiteSpace(contactName) || contactName.Trim().Length > 150
            || contactPhone?.Length > 20 || contactEmail?.Length > 256
            || (string.IsNullOrWhiteSpace(contactPhone) && string.IsNullOrWhiteSpace(contactEmail)))
            throw new ArgumentException("The booking needs a contact name and a phone or email.");

        var booking = CreatePendingRequest(travelerUserId, offer.ServiceId, offer.StartAtUtc, offer.EndAtUtc,
            offer.Quantity, offer.TotalPrice, nowUtc, itineraryId, serviceOption, specialRequest, paymentPolicy,
            depositPercent);
        booking.OfferId = offer.Id;
        booking.ContactName = contactName.Trim();
        booking.ContactPhone = string.IsNullOrWhiteSpace(contactPhone) ? null : contactPhone.Trim();
        booking.ContactEmail = string.IsNullOrWhiteSpace(contactEmail) ? null : contactEmail.Trim();
        if (!booking.TryAccept(offer.ProviderUserId, nowUtc, agreedUpFront: true))
            throw new InvalidOperationException("The offer cannot become a booking: the payment window is too short.");
        return booking;
    }

    /// <summary>
    /// UC-79 accept (spec §4). Nothing due online → <see cref="Confirmed"/> (legacy PayAtVenue path);
    /// otherwise <see cref="AwaitingPayment"/> until <see cref="PaymentDeadlineUtc"/>.
    /// Capacity and the provider channel are re-checked by the caller (SB-05).
    /// </summary>
    /// <param name="agreedUpFront">
    /// TM-253 (D4): the provider already agreed (an accepted stay offer or a suggested time the traveler took), so the
    /// response deadline does not apply; the payment window still does.
    /// </param>
    public bool TryAccept(long actorUserId, DateTimeOffset nowUtc, bool agreedUpFront = false)
    {
        if (!CanRespond(actorUserId, nowUtc, agreedUpFront)) return false;
        if (!RequiresOnlinePayment) return TryDecide(Confirmed, null, actorUserId, nowUtc, agreedUpFront);
        if (!HasPaymentWindow(nowUtc)) return false;

        Status = AwaitingPayment;
        PaymentDeadlineUtc = PaymentDeadlineFor(nowUtc);
        RespondedByUserId = actorUserId;
        RespondedAtUtc = nowUtc.ToUniversalTime();
        CommissionAmount = 0;
        return true;
    }

    public bool TryExpirePayment(DateTimeOffset nowUtc)
    {
        if (Status != AwaitingPayment || PaymentDeadlineUtc is null || nowUtc < PaymentDeadlineUtc) return false;
        Status = PaymentExpired;
        CommissionAmount = 0;
        return true;
    }

    /// <summary>
    /// TM-231 §12.3 C8–C11: applies one gateway-verified payment. <paramref name="paidAtUtc"/> is the gateway's paid
    /// time, so a payment made in time still counts after the expiry job ran. <paramref name="capacityFree"/> is the
    /// caller's capacity check under the booking and day locks; it only matters when reinstating (C9).
    /// Money is never dropped: whatever cannot confirm the booking becomes a pending refund.
    /// </summary>
    public ServicePaymentOutcome ApplyVerifiedPayment(decimal amount, DateTimeOffset paidAtUtc, bool capacityFree,
        DateTimeOffset nowUtc)
    {
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
        var paidAt = paidAtUtc.ToUniversalTime();

        if (PaymentStatus != PaymentStatusUnpaid)
        {
            AddRefundablePayment(amount, paidAt);
            return ServicePaymentOutcome.DuplicateRefund;
        }

        var now = nowUtc.ToUniversalTime();
        var ended = HasServiceWindowEnded(now);
        var paidInTime = PaymentDeadlineUtc is DateTimeOffset deadline && paidAt <= deadline;
        if (Status == AwaitingPayment && paidInTime && !ended)
        {
            ConfirmPaid(amount, paidAt);
            return ServicePaymentOutcome.Confirmed;
        }

        if (Status == AwaitingPayment) TryExpirePayment(now > paidAt ? now : paidAt);
        if (Status == PaymentExpired && paidInTime && capacityFree && !ended)
        {
            ConfirmPaid(amount, paidAt);
            return ServicePaymentOutcome.Reinstated;
        }

        if (Status is AwaitingPayment or PaymentExpired)
        {
            Status = Cancelled;
            CancelledBy = CancelledBySystem;
            CancelledAtUtc = now;
            CommissionAmount = 0;
        }

        AddRefundablePayment(amount, paidAt);
        return ServicePaymentOutcome.RefundPending;
    }

    private void ConfirmPaid(decimal amount, DateTimeOffset paidAtUtc)
    {
        Status = Confirmed;
        PaymentStatus = PaymentPolicy == CommercialService.PaymentPolicyDeposit ? PaymentStatusDepositPaid : PaymentStatusPaid;
        AmountPaid = amount;
        PaidAtUtc = paidAtUtc;
    }

    private void AddRefundablePayment(decimal amount, DateTimeOffset paidAtUtc)
    {
        AmountPaid += amount;
        PaidAtUtc ??= paidAtUtc;
        OpenRefund(amount);
    }

    private bool CanRespond(long actorUserId, DateTimeOffset nowUtc, bool agreedUpFront = false) =>
        RequestSubmittedAtUtc is not null && Status == PendingConfirmation && actorUserId > 0
        && nowUtc >= RequestSubmittedAtUtc && (agreedUpFront || nowUtc < ResponseDeadlineUtc);

    public void SetSubmission(Guid key, string hash, string contactName, string contactPhone, string contactEmail)
    {
        if (SubmitKey.HasValue || key == Guid.Empty || hash.Length != 64
            || string.IsNullOrWhiteSpace(contactName) || contactName.Length > 150
            || string.IsNullOrWhiteSpace(contactPhone) || contactPhone.Length > 20
            || string.IsNullOrWhiteSpace(contactEmail) || contactEmail.Length > 256)
            throw new ArgumentException("Invalid booking submission details.");

        SubmitKey = key;
        SubmitHash = hash;
        ContactName = contactName;
        ContactPhone = contactPhone;
        ContactEmail = contactEmail;
    }

    public bool TryDecide(string decision, string? reason, long actorUserId, DateTimeOffset nowUtc)
        => TryDecide(decision, reason, actorUserId, nowUtc, false);

    private bool TryDecide(string decision, string? reason, long actorUserId, DateTimeOffset nowUtc, bool agreedUpFront)
    {
        if (!CanRespond(actorUserId, nowUtc, agreedUpFront) || decision is not (Confirmed or Rejected)) return false;
        // A prepaid request is confirmed by its payment, never directly (use TryAccept).
        if (decision == Confirmed && RequiresOnlinePayment) return false;
        if (decision == Rejected && (string.IsNullOrWhiteSpace(reason)
            || reason.Trim().Length > RejectionReasonMaxLength)) return false;

        Status = decision;
        RejectionReason = decision == Rejected ? reason!.Trim() : null;
        RespondedByUserId = actorUserId;
        RespondedAtUtc = nowUtc.ToUniversalTime();
        CommissionAmount = 0;
        return true;
    }

    private bool IsPendingWindowOpen(DateTimeOffset nowUtc) =>
        RequestSubmittedAtUtc is not null && Status == PendingConfirmation
        && nowUtc >= RequestSubmittedAtUtc && nowUtc < ResponseDeadlineUtc;

    public bool TryCancel(DateTimeOffset nowUtc)
    {
        if (!IsPendingWindowOpen(nowUtc)) return false;

        Status = Cancelled;
        CommissionAmount = 0;
        return true;
    }

    /// <summary>True once the booked service window has already ended, so a late-arriving payment cannot activate it.</summary>
    public bool HasServiceWindowEnded(DateTimeOffset nowUtc)
    {
        var end = EndAtUtc ?? (ReadUse()?.Restaurant == true ? StartAtUtc + RestaurantDefaultDuration : NoShowAvailableAtUtc);
        return nowUtc.ToUniversalTime() >= end;
    }

    private bool HasStartedOrDisputedUse() =>
        ReadUse() is { } use && (use.Stage is not ("Ready" or "Delivery") || use.Issue != null);

    /// <summary>TM-231 §12.4 D1: whether <see cref="TryCancelByTraveler"/> would succeed now.</summary>
    public bool CanCancelByTraveler(DateTimeOffset nowUtc)
    {
        var now = nowUtc.ToUniversalTime();
        return IsPendingWindowOpen(now)
            || (RequestSubmittedAtUtc is not null && Status is AwaitingPayment or Confirmed
                && now < StartAtUtc && !HasStartedOrDisputedUse());
    }

    /// <summary>TM-231 §12.4 D2: what the provider would owe back if the traveler cancelled now (0 when not cancellable).</summary>
    public decimal RefundIfCancelledByTraveler(DateTimeOffset nowUtc) =>
        CanCancelByTraveler(nowUtc) ? RefundOfBookingPayment(RefundPercentFor(nowUtc)) : 0m;

    /// <summary>
    /// TM-231 §12.4 D1–D2. Cancels on the traveler's behalf: a pending request (existing window rule), an accepted
    /// request still awaiting payment (nothing to refund) or a confirmed booking before its start. Money already paid
    /// is refunded by notice tier (<see cref="RefundPercentFor"/>); the provider pays it back (P6).
    /// </summary>
    public bool TryCancelByTraveler(DateTimeOffset nowUtc)
    {
        var now = nowUtc.ToUniversalTime();
        if (!CanCancelByTraveler(now)) return false;
        StampCancellation(CancelledByTraveler, null, now);
        // Nothing was paid for a pending request, so its refund is 0 and RefundStatus stays None.
        ScheduleRefundOfBookingPayment(RefundPercentFor(now));
        return true;
    }

    /// <summary>
    /// TM-253: whether <see cref="TryCancelByProvider"/> would succeed with a valid reason. The provider detail exposes it
    /// so the Web never offers a cancellation the server refuses (use started, or an open issue awaits Staff).
    /// </summary>
    public bool CanCancelByProvider() =>
        !HasStartedOrDisputedUse() && RequestSubmittedAtUtc is not null && Status is AwaitingPayment or Confirmed;

    /// <summary>
    /// TM-231 §12.4 D3. A provider can cancel an accepted request (awaiting payment) or a confirmed booking that has
    /// no outcome yet; it needs a reason and refunds everything paid for the booking.
    /// </summary>
    public bool TryCancelByProvider(string? reason, DateTimeOffset nowUtc)
    {
        var text = reason?.Trim();
        if (!CanCancelByProvider() || string.IsNullOrEmpty(text) || text.Length > CancellationReasonMaxLength)
            return false;

        var now = nowUtc.ToUniversalTime();
        StampCancellation(CancelledByProvider, text, now);
        ScheduleRefundOfBookingPayment(FullRefundPercent);
        return true;
    }

    /// <summary>
    /// TM-231 §12.4 D4. The provider confirms it transferred the pending refund. Repeating the recorded reference is
    /// accepted (idempotent); another reference after completion, or no pending refund, is rejected.
    /// </summary>
    public bool TryConfirmRefund(string? reference, DateTimeOffset nowUtc)
    {
        var text = reference?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > RefundReferenceMaxLength) return false;
        if (RefundReference != null) return RefundReference == text;
        if (RefundStatus != RefundStatusPending || RefundAmount <= RefundSettled) return false;
        RefundReported = RefundAmount - RefundSettled;
        RefundReference = text;
        RefundReportedAt = nowUtc.ToUniversalTime();
        return true;
    }

    public decimal RefundSettled { get; private set; }
    public decimal RefundReported { get; private set; }
    public DateTimeOffset? RefundReportedAt { get; private set; }
    public DateTimeOffset? RefundDisputedAt { get; private set; }

    private void OpenRefund(decimal amount)
    {
        if (RefundStatus == RefundStatusCompleted)
        {
            RefundReference = null;
            RefundedAtUtc = null;
        }
        RefundAmount += amount;
        RefundStatus = RefundStatusPending;
    }

    // Keep new money separate from a transfer already being checked.
    public bool ReviewRefund(string decision, DateTimeOffset now)
    {
        if (RefundStatus != RefundStatusPending) return false;
        if (decision == "dispute" && RefundDisputedAt == null)
        {
            RefundDisputedAt = now.ToUniversalTime();
            return true;
        }
        if (decision == "retry" && RefundDisputedAt != null && RefundReported > 0)
        {
            RefundReported = 0;
            RefundReportedAt = null;
            RefundReference = null;
            RefundDisputedAt = null;
            return true;
        }
        if (decision is not ("received" or "verified") || RefundReported <= 0
            || (decision == "verified" && RefundDisputedAt == null)) return false;
        RefundSettled += RefundReported;
        RefundReported = 0;
        RefundReportedAt = null;
        RefundDisputedAt = null;
        if (RefundSettled == RefundAmount)
        {
            RefundStatus = RefundStatusCompleted;
            RefundedAtUtc = now.ToUniversalTime();
        }
        else RefundReference = null;
        return true;
    }

    /// <summary>
    /// Spec D2: server time against the start, with inclusive lower bounds: ≥ 48h → 100, ≥ 24h → 50, else 0.
    /// </summary>
    public int RefundPercentFor(DateTimeOffset nowUtc)
    {
        var notice = StartAtUtc - nowUtc.ToUniversalTime();
        return notice >= FullRefundNotice ? FullRefundPercent : notice >= HalfRefundNotice ? HalfRefundPercent : 0;
    }

    private void StampCancellation(string cancelledBy, string? reason, DateTimeOffset nowUtc)
    {
        Status = Cancelled;
        CancelledBy = cancelledBy;
        CancellationReason = reason;
        CancelledAtUtc = nowUtc;
        CommissionAmount = 0;
    }

    /// <summary>
    /// Refunds <paramref name="percent"/> of what was paid for the booking itself, i.e. not counting duplicate payments
    /// already scheduled for refund (C11), whose amount is kept. A zero refund leaves <see cref="RefundStatus"/> alone.
    /// </summary>
    private void ScheduleRefundOfBookingPayment(int percent)
    {
        var refund = RefundOfBookingPayment(percent);
        if (refund <= 0) return;

        OpenRefund(refund);
    }

    private decimal RefundOfBookingPayment(int percent) =>
        decimal.Floor((AmountPaid - RefundAmount) * percent / 100m);

    public bool TryExpire(DateTimeOffset nowUtc)
    {
        if (RequestSubmittedAtUtc is null || Status != PendingConfirmation || nowUtc < ResponseDeadlineUtc)
            return false;
        Status = Expired;
        CommissionAmount = 0;
        return true;
    }

    public bool TryRecordOutcome(string outcome, decimal? actualAmount, long actorUserId, DateTimeOffset nowUtc)
    {
        // A restaurant service record closes through its own steps (seat, bill, no-show after the hold time).
        if (FulfilmentJson != null && (outcome != NoShow || ReadUse() is not { Restaurant: false, Issue: null, Stage: "Ready" or "Delivery" }))
            return false;
        if (RequestSubmittedAtUtc is null || Status != Confirmed || actorUserId <= 0
            || CommissionStatementId is not null
            || nowUtc < (outcome == NoShow ? NoShowAvailableAtUtc : OutcomeAvailableAtUtc)
            || (FulfilmentJson == null && nowUtc >= AutoCompleteAtUtc)
            || outcome is not (Completed or NoShow)) return false;
        if (outcome == NoShow && actualAmount is not (null or 0)) return false;
        if (outcome == Completed && RequiresOnlinePayment)
        {
            // TM-231 SB-11 / P7: a prepaid booking is billed on its frozen price; the provider only picks the outcome.
            if (actualAmount is not null && actualAmount != TotalPrice) return false;
            SetOutcome(Completed, TotalPrice, actorUserId, nowUtc, false);
            return true;
        }
        if (outcome == Completed && (actualAmount is null || actualAmount <= 0
            || actualAmount > MaximumAmount || decimal.Round(actualAmount.Value, 2) != actualAmount)) return false;

        SetOutcome(outcome, outcome == NoShow ? 0 : actualAmount!.Value, actorUserId, nowUtc, false);
        // A stay or rental record shows the no-show too, so the traveler can contest it.
        if (outcome == NoShow && ReadUse() is { } use)
            FulfilmentJson = System.Text.Json.JsonSerializer.Serialize(use with { Stage = "NoShow" });
        return true;
    }

    public void AssignCommissionStatement(long statementId)
    {
        if (statementId <= 0) throw new ArgumentOutOfRangeException(nameof(statementId));
        if (Status != Completed) throw new InvalidOperationException("Only completed service bookings can be assigned to a commission statement.");
        if (CommissionStatementId is not null && CommissionStatementId != statementId)
        {
            throw new InvalidOperationException("Service booking is already assigned to another commission statement.");
        }

        CommissionStatementId = statementId;
    }

    public bool TryDefaultComplete(DateTimeOffset nowUtc)
    {
        if (RequestSubmittedAtUtc is null || Status != Confirmed || FulfilmentJson != null || nowUtc < AutoCompleteAtUtc) return false;
        SetOutcome(Completed, TotalPrice, null, nowUtc, true);
        return true;
    }

    private void SetOutcome(string outcome, decimal actualAmount, long? actorUserId,
        DateTimeOffset nowUtc, bool automatic, decimal? commissionBase = null)
    {
        Status = outcome;
        ActualAmount = actualAmount;
        CommissionAmount = outcome == NoShow ? 0 : decimal.Floor((commissionBase ?? actualAmount) * CommissionRate);
        OutcomeByUserId = actorUserId;
        OutcomeAtUtc = nowUtc.ToUniversalTime();
        IsAutoCompleted = automatic;
    }

    public static DateOnly VietnamDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(instant.ToOffset(VietnamOffset).DateTime);

    /// <summary>The instant at <paramref name="time"/> on the Vietnam date of <paramref name="instant"/>, in UTC.</summary>
    public static DateTimeOffset VietnamDateAt(DateTimeOffset instant, TimeOnly time) =>
        new DateTimeOffset(VietnamDate(instant).ToDateTime(time), VietnamOffset).ToUniversalTime();

    /// <summary>The instant at <paramref name="time"/> on the Vietnam calendar <paramref name="day"/>, in UTC.</summary>
    public static DateTimeOffset VietnamDateAt(DateOnly day, TimeOnly time) =>
        new DateTimeOffset(day.ToDateTime(time), VietnamOffset).ToUniversalTime();

    private static DateTimeOffset VietnamMidnight(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), VietnamOffset).ToUniversalTime();
}