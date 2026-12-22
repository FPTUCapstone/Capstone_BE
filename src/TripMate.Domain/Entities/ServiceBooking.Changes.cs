using System.Text.Json;

namespace TripMate.Domain.Entities;

/// <summary>
/// A proposed change of a confirmed booking (time, end, party/room/vehicle count, service), with the version it was made
/// against. Nothing is held while it is pending: the original booking keeps its place until the other party accepts,
/// and capacity is checked again at that moment. <see cref="TargetTerms"/> (TM-253) are the full terms of another
/// service, captured with the proposal and frozen on the booking when it is accepted; null when the service stays.
/// </summary>
public record ServiceChange(int Id, string By, DateTimeOffset At, DateTimeOffset ExpiresAt, string Status,
    DateTimeOffset Start, DateTimeOffset? End, int Quantity, long ServiceId, string ServiceName, decimal Amount,
    DateTimeOffset OldStart, DateTimeOffset? OldEnd, int OldQuantity, long OldServiceId, decimal OldAmount,
    string Note, DateTimeOffset? DecidedAt = null, string? Reason = null, decimal Refund = 0, decimal Due = 0,
    int? Guests = null, int? OldGuests = null, ReturnTerms? Terms = null, bool Extension = false,
    ServiceTerms? TargetTerms = null);

public enum ServiceChangeResult
{
    Applied,
    Rejected,
    Withdrawn,
    Invalid,
    Stale,
}

public sealed partial class ServiceBooking
{
    public const string ChangePending = "Pending", ChangeAccepted = "Accepted", ChangeRejected = "Rejected",
        ChangeExpired = "Expired", ChangeWithdrawn = "Withdrawn";
    public static readonly TimeSpan ChangeValidity = TimeSpan.FromHours(24);
    public const int MaxChanges = 10;

    /// <summary>The changes, with pending ones past their deadline shown as expired.</summary>
    public IReadOnlyList<ServiceChange> ChangesAt(DateTimeOffset now) =>
        (ReadUse()?.Changes ?? []).Select(change => change.Status == ChangePending && now >= change.ExpiresAt
            ? change with { Status = ChangeExpired } : change).ToList();

    /// <summary>
    /// TM-253: the frozen terms when they describe the booking's current service, otherwise null (the caller then reads
    /// the live service, as for a booking made before terms were frozen). Terms without a service id were written before
    /// it was recorded; they describe the original service, so an accepted change to another service makes them stale.
    /// </summary>
    public ServiceTerms? AgreedTerms()
    {
        var use = ReadUse();
        if (use?.Terms is not { } terms) return null;
        if (terms.ServiceId is long serviceId) return serviceId == ServiceId ? terms : null;
        return use.Changes?.Any(change => change.Status == ChangeAccepted && change.ServiceId != change.OldServiceId) == true
            ? null : terms;
    }

    /// <summary>
    /// Before the service starts any change can be proposed; once it started (seated, room or vehicle in use) only an
    /// extension of the end. One open proposal at a time, by the traveler or the provider.
    /// </summary>
    public string? ChangeMode(DateTimeOffset now)
    {
        var s = ReadUse();
        if (s == null || Status != Confirmed || s.Issue != null || (s.Changes?.Count ?? 0) >= MaxChanges
            || ChangesAt(now).Any(change => change.Status == ChangePending)) return null;
        if (s.Stage is "Ready" && now < StartAtUtc) return "any";
        if (s.Stage is "Active" or "Seated" && EndAtUtc is DateTimeOffset end && now < end) return "extend";
        return null;
    }

    /// <summary>
    /// Records a proposal. Returns null when it is acceptable, otherwise the reason it is not.
    /// <paramref name="targetTerms"/> are the terms of another service, kept only when the service changes.
    /// </summary>
    public string? ProposeChange(string role, DateTimeOffset now, DateTimeOffset start, DateTimeOffset? end, int quantity,
        long serviceId, string serviceName, decimal amount, string? note, int? guests = null, ReturnTerms? terms = null,
        ServiceTerms? targetTerms = null)
    {
        var mode = ChangeMode(now);
        if (role is not ("traveler" or "provider") || mode == null) return "Đơn hiện không thể đề xuất thay đổi.";
        start = start.ToUniversalTime();
        end = end?.ToUniversalTime();
        note = note?.Trim() ?? "";
        if (note.Length > 600 || quantity <= 0 || amount < 0 || amount > MaximumAmount || decimal.Round(amount, 2) != amount
            || (end is DateTimeOffset e && e <= start) || (EndAtUtc != null && end == null))
            return "Thông tin thay đổi không hợp lệ.";
        var use = ReadUse()!;
        if (guests != null && (!IsStay(use) || guests is < 1 or > 50 || mode == "extend"))
            return "Chỉ đổi số khách trước khi nhận phòng, từ 1 đến 50 khách.";
        if (start == StartAtUtc && end == EndAtUtc && quantity == Quantity && serviceId == ServiceId && amount == TotalPrice
            && (guests == null || guests == use.Guests))
            return "Đề xuất không thay đổi gì.";
        if (mode == "extend" && (start != StartAtUtc || quantity != Quantity || serviceId != ServiceId || end <= EndAtUtc))
            return "Dịch vụ đang diễn ra chỉ có thể gia hạn thời gian kết thúc.";
        if (mode == "any" && start <= now) return "Thời gian mới phải ở tương lai.";

        var s = use;
        if (serviceId == ServiceId) terms = new(s.Security / Quantity, s.LatePolicy);
        if (terms != null && !terms.Fits(quantity, Math.Max(0, amount - NetPrepaid)))
            return "Tổng tiền và bảo đảm vượt giới hạn.";
        var current = mode == "extend" ? EndAtUtc!.Value : StartAtUtc;
        var expires = now + ChangeValidity < current ? now + ChangeValidity : current;
        var changes = s.Changes ?? [];
        changes.Add(new ServiceChange(changes.Count + 1, role, now, expires, ChangePending, start, end, quantity, serviceId,
            serviceName, amount, StartAtUtc, EndAtUtc, Quantity, ServiceId, TotalPrice, note,
            Guests: guests ?? s.Guests, OldGuests: s.Guests, Terms: terms, Extension: mode == "extend",
            TargetTerms: serviceId == ServiceId ? null : targetTerms));
        WriteUse(s with { Changes = changes });
        return null;
    }

    /// <summary>
    /// The other party accepts or rejects; the proposer may withdraw. Acceptance needs <paramref name="capacityFits"/>
    /// (checked by the caller with this booking excluded) and the booking unchanged since the proposal. Money: before the
    /// start, prepaid money above the new price is refunded (a traveler reducing the party or rooms pays the notice tier
    /// on the removed part, any other reduction is refunded in full) and the venue balance follows the new price; after
    /// the start an extension's price is added to what is collected at the end. Nothing is charged online.
    /// </summary>
    public ServiceChangeResult DecideChange(int id, string role, string decision, string? reason, DateTimeOffset now,
        bool capacityFits)
    {
        var s = ReadUse();
        var change = s?.Changes?.FirstOrDefault(item => item.Id == id);
        reason = reason?.Trim();
        if (s == null || change == null || change.Status != ChangePending || now >= change.ExpiresAt
            || reason?.Length > 600 || role is not ("traveler" or "provider")) return ServiceChangeResult.Invalid;
        if (decision == "withdraw" ? role != change.By : role == change.By || decision is not ("accept" or "reject"))
            return ServiceChangeResult.Invalid;
        var index = s.Changes!.IndexOf(change);
        if (decision != "accept")
        {
            s.Changes[index] = change with { Status = decision == "withdraw" ? ChangeWithdrawn : ChangeRejected, DecidedAt = now, Reason = reason };
            WriteUse(s);
            return decision == "withdraw" ? ServiceChangeResult.Withdrawn : ServiceChangeResult.Rejected;
        }
        if (Status != Confirmed || StartAtUtc != change.OldStart || EndAtUtc != change.OldEnd || Quantity != change.OldQuantity
            || ServiceId != change.OldServiceId || TotalPrice != change.OldAmount) return ServiceChangeResult.Stale;
        // TM-253: a move to another service recorded before target terms were captured cannot guarantee what the traveler
        // agreed to, so a booking with frozen terms asks for a new proposal instead of reading the live service.
        var switching = change.ServiceId != change.OldServiceId;
        if (switching && change.TargetTerms == null && s.Terms != null) return ServiceChangeResult.Stale;
        if (!capacityFits) return ServiceChangeResult.Invalid;

        var started = s.Stage != "Ready";
        if (s.Issue != null || (started && (s.Stage is not ("Active" or "Seated") || !change.Extension))
            || (!started && change.Start <= now)) return ServiceChangeResult.Stale;
        var onlyGuests = change.Guests != s.Guests && change.Guests != null && change.Amount == TotalPrice
            && change.Start == StartAtUtc && change.End == EndAtUtc && change.Quantity == Quantity && change.ServiceId == ServiceId;
        decimal refund = 0, due;
        var use = s;
        if (onlyGuests) due = 0;
        else if (started)
        {
            due = Math.Max(0, change.Amount - TotalPrice);
            use = use with { Added = use.Added + due };
        }
        else
        {
            var net = NetPrepaid;
            if (net > change.Amount)
            {
                var percent = change.By == "traveler" && change.Quantity < change.OldQuantity ? RefundPercentFor(now) : FullRefundPercent;
                refund = decimal.Floor((net - change.Amount) * percent / 100m);
            }
            due = Math.Max(0, change.Amount - net);
            use = use with
            {
                Balance = due,
                Security = (change.Terms?.SecurityPerUnit ?? (use.Security / change.OldQuantity)) * change.Quantity,
                LatePolicy = change.Terms == null ? use.LatePolicy : change.Terms.Policy,
            };
        }

        // TM-253: the terms of the new service, as captured with the proposal, are frozen in this same write.
        use = use with { Guests = change.Guests ?? use.Guests, Terms = switching && change.TargetTerms != null ? change.TargetTerms : use.Terms };
        StartAtUtc = change.Start;
        EndAtUtc = change.End;
        Quantity = change.Quantity;
        ServiceId = change.ServiceId;
        ServiceOption = change.ServiceName;
        TotalPrice = change.Amount;
        use.Changes![index] = change with { Status = ChangeAccepted, DecidedAt = now, Reason = reason, Refund = refund, Due = due };
        use.Entries.Add(new("change", role, now, $"Thay đổi #{change.Id}", change.Amount));
        WriteUse(use);
        if (refund > 0) OpenRefund(refund);
        return ServiceChangeResult.Applied;
    }
}