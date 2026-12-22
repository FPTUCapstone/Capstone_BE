using System.Text.Json;

namespace TripMate.Domain.Entities;

public record ServiceEntry(string Action, string Role, DateTimeOffset At, string Note, decimal Amount);

/// <summary>
/// One line of a bill or of check-out charges. Discounts lower the total; damage is compensation, never service revenue.
/// </summary>
public record BillLine(string Name, string Kind, decimal Quantity, decimal UnitPrice)
{
    public const string Item = "item", Surcharge = "surcharge", Discount = "discount", Damage = "damage";
    public const int MaxLines = 50, NameMaxLength = 120;
    public decimal Total => decimal.Round(Quantity * UnitPrice, 2) * (Kind == Discount ? -1 : 1);

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Name) && Name.Trim().Length <= NameMaxLength
        && Kind is Item or Surcharge or Discount or Damage
        && Quantity > 0 && Quantity <= 1000 && decimal.Round(Quantity, 2) == Quantity
        && UnitPrice >= 0 && UnitPrice <= ServiceBooking.MaximumAmount && decimal.Round(UnitPrice, 2) == UnitPrice;
}

/// <summary>
/// The service record kept in <c>fulfilment_json</c>. Every field added after the first release has a default, so records
/// written earlier still read. Money: <see cref="Balance"/> is what the booking expects at the venue before the service,
/// <see cref="Bill"/> the restaurant bill or a stay's check-out charges, <see cref="Due"/> what is awaiting collection,
/// <see cref="Collected"/> what the provider confirmed receiving at the venue, <see cref="Outstanding"/> what Staff
/// concluded was never paid, <see cref="Added"/> approved changes made after the service started.
/// <see cref="Terms"/> (TM-253) are the service terms agreed when the request was sent; null on older records.
/// </summary>
public record ServiceUse(bool Vehicle, decimal Security, decimal Balance, string Stage, List<ServiceEntry> Entries,
    decimal Deduction = 0, string? Issue = null, string? Delivery = null, decimal Bill = 0, bool Restaurant = false,
    List<BillLine>? Lines = null, decimal Due = 0, bool Reported = false, decimal Collected = 0, decimal Outstanding = 0,
    string? After = null, decimal Added = 0, DateTimeOffset? Suggested = null, List<ServiceChange>? Changes = null,
    DateTimeOffset? Reminded = null, int HoldMinutes = 15, int EarlyMinutes = 60, int? Guests = null,
    LateFeePolicy? LatePolicy = null, decimal LateFee = 0, ServiceTerms? Terms = null);

public sealed partial class ServiceBooking
{
    public const decimal CommissionRate = 0.10m;
    /// <summary>The line Staff adds when lowering a disputed bill or charge.</summary>
    public const string StaffAdjustmentName = "Điều chỉnh theo kết luận của TripMate";
    /// <summary>A record nobody moved for a day after the service ended is reminded, then sent to Staff 48 hours later.</summary>
    public static readonly TimeSpan OverdueReminderAfter = TimeSpan.FromHours(24);
    public static readonly TimeSpan OverdueEscalationAfter = TimeSpan.FromHours(48);
    public static readonly TimeSpan ResponseGrace = TimeSpan.FromHours(24);

    public string? FulfilmentJson { get; private set; }
    public bool NeedsReview { get; private set; }

    /// <param name="terms">TM-253 (D3): the terms the traveler agreed to, frozen with the record.</param>
    public void PlanUse(CommercialService? service, int? guests = null, ServiceTerms? terms = null)
    {
        if (FulfilmentJson != null || service?.ServiceCategory is not ("Hotel" or "Vehicle" or "Restaurant")) return;
        var vehicle = service.ServiceCategory == "Vehicle";
        var returnTerms = LateFeePolicy.For(service);
        // A restaurant has no security deposit: the balance is what the estimate leaves to pay at the table. Its hold
        // terms are stored with the booking so later policy changes never alter it.
        FulfilmentJson = JsonSerializer.Serialize(new ServiceUse(vehicle,
            returnTerms.SecurityPerUnit * Quantity,
            TotalPrice - AmountDueOnline, "Ready", [], Restaurant: service.ServiceCategory == "Restaurant",
            HoldMinutes: (int)RestaurantHoldTime.TotalMinutes, EarlyMinutes: (int)RestaurantEarlySeating.TotalMinutes,
            Guests: service.ServiceCategory == CommercialService.CategoryHotel ? guests : null, LatePolicy: returnTerms.Policy,
            Terms: terms));
    }

    /// <summary>A hotel stay record: neither a vehicle rental nor a restaurant reservation.</summary>
    private static bool IsStay(ServiceUse s) => !s.Vehicle && !s.Restaurant;

    public ServiceUse? ReadUse() => FulfilmentJson == null ? null : JsonSerializer.Deserialize<ServiceUse>(FulfilmentJson);

    private void WriteUse(ServiceUse use)
    {
        FulfilmentJson = JsonSerializer.Serialize(use);
        NeedsReview = use.Issue != null;
    }

    /// <summary>The prepaid money that still belongs to the booking (duplicates and refunds removed).</summary>
    public decimal NetPrepaid => AmountPaid - RefundAmount;

    public string[] Actions(string role, DateTimeOffset now)
    {
        var s = ReadUse();
        if (s == null || Status is not (Confirmed or Completed or NoShow)) return [];
        if (s.Issue != null) return role == "admin" ? IssueActions(s) : [];
        if (Status == NoShow)
            return role == "traveler" && s.Stage == "NoShow" && now <= OutcomeAtUtc?.AddDays(7)
                && s.Entries.All(e => e.Action != "contest") ? ["contest"] : [];
        if (Status == Completed)
            return role == "traveler" && s.Stage == "Closed" && now <= OutcomeAtUtc?.AddDays(7) ? ["complain"] : [];
        if (s.Stage == "Payment") return PaymentActions(s, role, now);
        return s.Restaurant ? RestaurantActions(s, role, now) : RentalActions(s, role, now);
    }

    private static string[] IssueActions(ServiceUse s) => s.Issue switch
    {
        "Condition" or "Bill" => ["assess"],
        "Repay" => ["retry"],
        "Quality" => ["resolve"],
        "NoShow" => ["uphold", "overturn"],
        "Payment" => ["collected", "unpaid", "retry"],
        "Overdue" => s.Stage switch
        {
            "Ready" => ["noshow", "retry"],
            "Payment" => ["collected", "unpaid", "retry"],
            "Bill" or "Condition" => ["assess", "retry"],
            _ => ["retry"],
        },
        _ => ["verify", "retry"],
    };

    private string[] PaymentActions(ServiceUse s, string role, DateTimeOffset now) => role switch
    {
        "traveler" => s.Reported ? ["dispute"] : ["paid", "dispute"],
        "provider" => now >= s.Entries[^1].At + ResponseGrace ? ["collect", "unpaid", "escalate"] : ["collect", "unpaid"],
        _ => [],
    };

    private string[] RentalActions(ServiceUse s, string role, DateTimeOffset now)
    {
        if (role == "traveler") return s.Stage switch
        {
            "Ready" when s.Vehicle && now < StartAtUtc && s.Delivery == null => ["request"],
            // From the start the traveler can report not being served (no room, no vehicle, booking not found).
            "Ready" when now >= StartAtUtc => ["unserved"],
            "Delivery" => ["withdraw"],
            "Receipt" => ["receive", "dispute"],
            "Condition" => ["agree", "dispute"],
            "Refund" => ["received", "dispute"],
            "Repay" when now >= s.Entries[^1].At + ResponseGrace => ["dispute"],
            _ => []
        };
        if (role != "provider") return [];
        if (s.Stage is "Receipt" or "Condition" or "Refund" && now >= s.Entries[^1].At + ResponseGrace) return ["escalate"];
        return s.Stage switch
        {
            "Delivery" => ["deliver", "decline"],
            // A hotel may hand over the room early on the arrival date (early check-in, at its discretion); a vehicle
            // only from the agreed pick-up time, as it may still be out with the previous renter.
            "Ready" => [.. (now >= (IsStay(s) ? VietnamDateAt(StartAtUtc, TimeOnly.MinValue) : StartAtUtc)
                    && now < (EndAtUtc ?? StartAtUtc.AddDays(1)) ? ["start"] : Array.Empty<string>()),
                .. (now >= NoShowAvailableAtUtc ? ["noshow"] : Array.Empty<string>())],
            "Correct" => ["start"],
            "Active" => ["finish"],
            "Repay" => ["repay"],
            _ => []
        };
    }

    /// <summary>
    /// Restaurant: Ready → Seated (provider seats the party) → Bill (itemised bill) → agreed by the traveler or settled
    /// by Staff → Payment (only what is still owed) → Closed. A no-show can be recorded only after the hold time.
    /// </summary>
    private string[] RestaurantActions(ServiceUse s, string role, DateTimeOffset now)
    {
        var end = OccupiedUntil(StartAtUtc, EndAtUtc, CommercialService.CategoryRestaurant);
        if (role == "traveler") return s.Stage switch
        {
            "Ready" when now >= StartAtUtc => ["unserved"],
            "Seated" => ["dispute"],
            "Bill" => ["agree", "dispute"],
            _ => [],
        };
        if (role != "provider") return [];
        return s.Stage switch
        {
            "Ready" => [.. (now >= StartAtUtc - TimeSpan.FromMinutes(s.EarlyMinutes) && now < end ? ["seat"] : Array.Empty<string>()),
                .. (now >= NoShowAvailableAtUtc ? ["noshow"] : Array.Empty<string>())],
            "Seated" => ["bill"],
            "Bill" when now >= s.Entries[^1].At + ResponseGrace => ["escalate"],
            _ => [],
        };
    }

    /// <summary>Actions that need no note: confirmations by the other party.</summary>
    private static readonly string[] NoNoteActions = ["receive", "agree", "received", "withdraw", "deliver", "collect"];

    /// <summary>
    /// Applies one step of the service record. <paramref name="lines"/> itemise a restaurant bill or a stay's check-out
    /// charges; when given, <paramref name="amount"/> must equal their server-side total.
    /// </summary>
    public bool ApplyUse(string role, long actor, DateTimeOffset now, string action, string? note, decimal amount,
        IReadOnlyList<BillLine>? lines = null)
    {
        if (actor <= 0 || !Actions(role, now).Contains(action)) return false;
        var s = ReadUse()!;
        note = note?.Trim() ?? "";
        if (note.Length > 600 || (note.Length < 5 && !NoNoteActions.Contains(action))) return false;
        if (amount < 0 || amount > MaximumAmount || amount != decimal.Round(amount, 2)) return false;
        var itemised = action is "bill" || (action == "finish" && IsStay(s));
        if (lines is { Count: > 0 } && (!itemised || lines.Count > BillLine.MaxLines || lines.Any(line => !line.IsValid)
            || lines.Sum(line => line.Total) != amount)) return false;
        if (!AmountAllowed(s, action, note, amount)) return false;

        if (action == "finish" && s.LatePolicy != null && lines?.Any(l =>
                l.Total > 0 && LateFeePolicy.ManualLateCharge().IsMatch(l.Name)) == true) return false;
        var issueOrigin = s.Issue;
        var next = Transition(s, action, note, amount, lines, now);
        if (action == "finish" && (next.Bill + TotalPrice > MaximumAmount || next.Bill + s.Added > MaximumAmount))
            return false;
        next.Entries.Add(new(action, role, now, note, action == "finish" ? amount + next.LateFee : amount));
        if (next.Stage == "Settle") next = Settle(next);
        WriteUse(next);

        if (action == "noshow") SetOutcome(NoShow, 0, actor, now, false);
        else if ((action == "verify" && issueOrigin == "Seating" && s.Stage == "Ready") || action == "overturn")
        {
            // The provider did not deliver a valid booking (or wrongly recorded a no-show): cancelled on the provider's
            // side, everything paid for the booking comes back.
            StampCancellation(CancelledByProvider, note, now.ToUniversalTime());
            ScheduleRefundOfBookingPayment(FullRefundPercent);
        }
        else if (next.Stage == "Closed" && Status == Confirmed) Complete(next, actor, now);
        return true;
    }

    private bool AmountAllowed(ServiceUse s, string action, string note, decimal amount) => action switch
    {
        "start" => amount == s.Balance + s.Security,
        "repay" => amount == s.Security - s.Deduction && s.Entries.All(e => e.Action != "repay" || e.Note != note),
        // A bill that differs from the estimate, any charge or deduction, and every Staff conclusion state their basis.
        "bill" => amount == TotalPrice || note.Length >= 15,
        "finish" when IsStay(s) => amount == 0 || note.Length >= 15,
        "finish" => amount <= s.Security && (amount == 0 || note.Length >= 15),
        "assess" => amount <= (s.Vehicle ? Math.Max(s.Deduction, s.Bill) : s.Bill) && note.Length >= 15,
        "collect" => amount == s.Due,
        "collected" => amount == s.Due && note.Length >= 15,
        // The provider's claim that nothing arrived needs a short note; Staff conclusions need their basis.
        "unpaid" => amount == 0 && (s.Issue == null || note.Length >= 15),
        "uphold" or "overturn" => note.Length >= 15 && amount == 0,
        "noshow" => amount == 0,
        _ => amount == 0,
    };

    private ServiceUse Transition(ServiceUse s, string action, string note, decimal amount, IReadOnlyList<BillLine>? lines,
        DateTimeOffset now) => action switch
        {
            "request" => s with { Stage = "Delivery", Delivery = note },
            "withdraw" or "decline" => s with { Stage = "Ready", Delivery = null },
            "deliver" => s with { Stage = "Ready" },
            // Handing over records what was collected at the venue; the traveler confirms it with "receive".
            "start" => s with { Stage = "Receipt", Collected = s.Balance },
            "receive" => s with { Stage = "Active" },
            "seat" => s with { Stage = "Seated" },
            "bill" => s with { Stage = "Bill", Bill = amount, Lines = LinesFor(lines, amount, "Tổng hóa đơn") },
            "finish" => ReturnStatement(s, now, amount, lines),
            "agree" => s with { Stage = "Settle" },
            "assess" when !s.Vehicle || s.LateFee > 0 => s with
            {
                Issue = null,
                Stage = "Settle",
                Bill = amount,
                Deduction = Math.Min(s.Security, amount),
                Lines = amount == s.Bill ? s.Lines : [.. s.Lines ?? [], new BillLine(StaffAdjustmentName, BillLine.Discount, 1, s.Bill - amount)],
            },
            "assess" => s with { Issue = null, Stage = "Settle", Deduction = amount },
            "repay" => s with { Stage = "Refund" },
            "received" => s with { Stage = "Closed" },
            "noshow" => s with { Stage = "NoShow", Issue = null },
            "unserved" => s with { Issue = "Seating" },
            "dispute" => s with { Issue = s.Stage switch { "Payment" => "Payment", "Bill" => "Bill", "Seated" or "Ready" => "Seating", _ => s.Stage } },
            "escalate" => s with { Issue = s.Stage == "Payment" ? "Payment" : s.Stage },
            // Staff on a not-served report: verify = provider fault (cancelled by the caller), retry = service goes ahead.
            "verify" or "retry" when s.Issue == "Seating" => s with { Issue = null },
            "retry" when s.Issue is "Overdue" or "Payment" => s with { Issue = null, Reminded = now },
            "verify" => s with { Issue = null, Stage = s.Stage == "Receipt" ? "Active" : "Closed" },
            "retry" => s with { Issue = null, Stage = s.Stage == "Receipt" ? "Correct" : "Repay" },
            "complain" => s with { Issue = "Quality" },
            "resolve" => s with { Stage = "Resolved", Issue = null },
            "contest" => s with { Issue = "NoShow" },
            "uphold" => s with { Issue = null },
            "overturn" => s with { Issue = null, Stage = "Overturned" },
            // Money at the venue: the traveler's report is not proof; only the provider's confirmation or Staff's
            // verified conclusion records a collection.
            "paid" => s with { Reported = true },
            "unpaid" when s.Issue == null => s with { Issue = "Payment" },
            "collect" or "collected" => s with { Issue = null, Collected = s.Collected + s.Due, Due = 0, Reported = false, Stage = s.After ?? "Closed" },
            "unpaid" => s with { Issue = null, Outstanding = s.Outstanding + s.Due, Due = 0, Reported = false, Stage = s.After ?? "Closed" },
            _ => throw new InvalidOperationException()
        };

    // The automatic line must never prevent a return when a very long delay reaches the money column limit.
    public decimal LateFeeAt(LateFeePolicy policy, DateTimeOffset now) =>
        Math.Min(policy.Charge(EndAtUtc, now, Quantity), decimal.Floor(Math.Max(0, MaximumAmount - TotalPrice)));

    private ServiceUse ReturnStatement(ServiceUse s, DateTimeOffset now, decimal amount, IReadOnlyList<BillLine>? lines)
    {
        var fee = s.LatePolicy is { } policy ? LateFeeAt(policy, now) : 0;
        if (s.Vehicle && fee == 0) return s with { Stage = "Condition", Deduction = amount };
        var items = amount == 0 ? new List<BillLine>() : LinesFor(lines, amount,
            s.Vehicle ? "Khấu trừ theo biên bản" : "Phụ thu khi trả phòng", s.Vehicle ? BillLine.Damage : BillLine.Surcharge);
        if (fee > 0) items.Add(new BillLine(LateFeePolicy.LineName, BillLine.Surcharge, 1, fee));
        return s with
        {
            Stage = "Condition",
            Bill = amount + fee,
            Deduction = Math.Min(s.Security, amount + fee),
            LateFee = fee,
            Lines = items,
        };
    }

    private static List<BillLine> LinesFor(IReadOnlyList<BillLine>? lines, decimal amount, string name,
        string kind = BillLine.Item) =>
        lines is { Count: > 0 } ? [.. lines.Select(line => line with { Name = line.Name.Trim() })] : [new BillLine(name, kind, 1, amount)];

    /// <summary>
    /// After the amounts are agreed: what is still owed goes to the Payment stage, money prepaid beyond the bill becomes
    /// one refund obligation, and the record moves on (Repay for a vehicle deposit, otherwise Closed).
    /// </summary>
    private ServiceUse Settle(ServiceUse s)
    {
        var after = s.Security > s.Deduction ? "Repay" : "Closed";
        decimal due;
        if (s.Restaurant)
        {
            var net = NetPrepaid;
            due = Math.Max(0, s.Bill - net);
            if (net > s.Bill) OpenRefund(net - s.Bill);
        }
        else due = Math.Max(0, s.Bill - s.Deduction) + s.Added;
        return due > 0 ? s with { Stage = "Payment", Due = due, After = after, Reported = false } : s with { Stage = after };
    }

    /// <summary>
    /// Completes the booking on what was actually charged. Commission (10 %, UC-63) is taken on service revenue only:
    /// the agreed service price, or the bill's items less discounts; never on surcharges, damage, refunds or money Staff
    /// concluded was not paid.
    /// </summary>
    private void Complete(ServiceUse s, long actor, DateTimeOffset now)
    {
        decimal actual, revenue;
        if (s.Restaurant)
        {
            actual = s.Bill;
            // Items less the provider's discounts, never above the final bill: a Staff reduction removes the disputed
            // part (often a surcharge) from the total without being charged against the food.
            revenue = s.Lines is { Count: > 0 } lines
                ? Math.Clamp(lines.Where(l => l.Kind == BillLine.Item
                    || (l.Kind == BillLine.Discount && l.Name != StaffAdjustmentName)).Sum(l => l.Total), 0, s.Bill)
                : s.Bill;
        }
        else
        {
            // Vehicle damage is compensation. A reduction applies to the late fee first.
            var vehicleDamage = s.Lines?.Where(l => l.Kind == BillLine.Damage).Sum(l => l.Total) ?? 0;
            actual = TotalPrice + (IsStay(s) ? s.Bill : Math.Clamp(s.Bill - vehicleDamage, 0, s.LateFee));
            revenue = TotalPrice;
        }
        // Only the unpaid extension reduces room/vehicle revenue. Return charges are not commissionable.
        var unpaidRevenue = s.Restaurant ? s.Outstanding : Math.Min(s.Outstanding, s.Added);
        SetOutcome(Completed, actual, actor, now, false, Math.Max(0, revenue - unpaidRevenue));
    }

    /// <summary>What remains to pay at the venue for a restaurant bill (never negative).</summary>
    public decimal RestaurantBalanceDue(decimal bill) => Math.Max(0, bill - NetPrepaid);

    /// <summary>
    /// A record still open a day after the service ended is reminded once; 48 hours later it goes to Staff. Silence is
    /// never taken as payment or refund. Returns "remind", "escalate" or null.
    /// </summary>
    public string? TryFlagOverdue(DateTimeOffset now)
    {
        var s = ReadUse();
        if (s == null || Status != Confirmed || s.Issue != null) return null;
        var end = s.Restaurant ? OccupiedUntil(StartAtUtc, EndAtUtc, CommercialService.CategoryRestaurant) : EndAtUtc ?? StartAtUtc.AddDays(1);
        if (now < end + OverdueReminderAfter) return null;
        if (s.Reminded is DateTimeOffset reminded && now < reminded + OverdueEscalationAfter) return null;
        var escalate = s.Reminded != null;
        var next = escalate ? s with { Issue = "Overdue" } : s with { Reminded = now };
        next.Entries.Add(new(escalate ? "overdue" : "remind", "system", now, "", 0));
        WriteUse(next);
        return escalate ? "escalate" : "remind";
    }
}