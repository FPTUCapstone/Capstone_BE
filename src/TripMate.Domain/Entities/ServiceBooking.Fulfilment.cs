using System.Text.Json;

namespace TripMate.Domain.Entities;

public record ServiceEntry(string Action, string Role, DateTimeOffset At, string Note, decimal Amount);
public record ServiceUse(bool Vehicle, decimal Security, decimal Balance, string Stage, List<ServiceEntry> Entries,
    decimal Deduction = 0, string? Issue = null, string? Delivery = null);

public sealed partial class ServiceBooking
{
    public string? FulfilmentJson { get; private set; }
    public bool NeedsReview { get; private set; }

    public void PlanUse(CommercialService? service)
    {
        if (FulfilmentJson != null || service?.ServiceCategory is not ("Hotel" or "Vehicle")) return;
        var vehicle = service.ServiceCategory == "Vehicle";
        FulfilmentJson = JsonSerializer.Serialize(new ServiceUse(vehicle,
            vehicle ? (service.RefundableDepositAmount ?? 0) * Quantity : 0,
            TotalPrice - AmountDueOnline, "Ready", []));
    }

    public ServiceUse? ReadUse() => FulfilmentJson == null ? null : JsonSerializer.Deserialize<ServiceUse>(FulfilmentJson);

    public string[] Actions(string role, DateTimeOffset now)
    {
        var s = ReadUse();
        if (s == null || Status is not (Confirmed or Completed)) return [];
        if (s.Issue != null)
            return role != "admin" ? [] : s.Issue switch
            {
                "Condition" => ["assess"],
                "Quality" => ["resolve"],
                _ => ["verify", "retry"]
            };
        if (Status == Completed)
            return role == "traveler" && s.Stage == "Closed" && now <= OutcomeAtUtc?.AddDays(7)
                ? ["complain"] : [];
        if (role == "traveler") return s.Stage switch
        {
            "Ready" when s.Vehicle && now < StartAtUtc && s.Delivery == null => ["request"],
            "Delivery" => ["withdraw"],
            "Receipt" => ["receive", "dispute"],
            "Condition" => ["agree", "dispute"],
            "Refund" => ["received", "dispute"],
            "Repay" when now >= s.Entries[^1].At.AddHours(24) => ["dispute"],
            _ => []
        };
        if (role != "provider") return [];
        if (s.Stage is "Receipt" or "Condition" or "Refund" && now >= s.Entries[^1].At.AddHours(24)) return ["escalate"];
        return s.Stage switch
        {
            "Delivery" => ["deliver", "decline"],
            "Ready" when now >= StartAtUtc && now < (EndAtUtc ?? StartAtUtc.AddDays(1)) => ["start"],
            "Correct" => ["start"],
            "Active" => ["finish"],
            "Repay" => ["repay"],
            _ => []
        };
    }

    public bool ApplyUse(string role, long actor, DateTimeOffset now, string action, string? note, decimal amount)
    {
        if (actor <= 0 || !Actions(role, now).Contains(action)) return false;
        var s = ReadUse()!;
        note = note?.Trim() ?? "";
        if (note.Length > 600 || (note.Length < 5 && action is not ("receive" or "agree" or "received" or "withdraw" or "deliver"))) return false;
        if (amount < 0 || amount != decimal.Round(amount, 2)) return false;
        if (action == "start")
        {
            if (amount != s.Balance + s.Security) return false;
        }
        else if (action == "repay")
        {
            if (amount != s.Security - s.Deduction || s.Entries.Any(e => e.Action == "repay" && e.Note == note)) return false;
        }
        else if (action is "finish" or "assess")
        {
            if (amount > (action == "assess" ? s.Deduction : s.Security) || (amount > 0 && note.Length < 15)) return false;
        }
        else if (amount != 0) return false;
        var next = action switch
        {
            "request" => s with { Stage = "Delivery", Delivery = note },
            "withdraw" or "decline" => s with { Stage = "Ready", Delivery = null },
            "deliver" => s with { Stage = "Ready" },
            "start" => s with { Stage = "Receipt" },
            "receive" => s with { Stage = "Active" },
            "finish" => s with { Stage = "Condition", Deduction = amount },
            "agree" => s with { Stage = s.Security > s.Deduction ? "Repay" : "Closed" },
            "assess" => s with { Issue = null, Stage = s.Security > amount ? "Repay" : "Closed", Deduction = amount },
            "repay" => s with { Stage = "Refund" },
            "received" => s with { Stage = "Closed" },
            "dispute" or "escalate" => s with { Issue = s.Stage },
            "verify" => s with { Issue = null, Stage = s.Stage == "Receipt" ? "Active" : "Closed" },
            "retry" => s with { Issue = null, Stage = s.Stage == "Receipt" ? "Correct" : "Repay" },
            "complain" => s with { Issue = "Quality" },
            "resolve" => s with { Stage = "Resolved", Issue = null },
            _ => throw new InvalidOperationException()
        };
        next.Entries.Add(new(action, role, now, note, amount));
        if (next.Stage == "Closed" && Status == Confirmed)
            SetOutcome(Completed, TotalPrice, actor, now, false);
        NeedsReview = next.Issue != null;
        FulfilmentJson = JsonSerializer.Serialize(next);
        return true;
    }
}