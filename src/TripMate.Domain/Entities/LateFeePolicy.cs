using System.Text.Json;
using System.Text.RegularExpressions;

namespace TripMate.Domain.Entities;

/// <summary>Frozen VND terms per room or vehicle. No opt-in means no new charges.</summary>
public sealed partial record LateFeePolicy(int PerHour, int GraceMinutes, int? Cap)
{
    public const int MaxPerUnit = 999999999;
    public const string LineName = "Phí trả trễ tự động";

    [GeneratedRegex(@"(?:trả(?:\s+(?:phòng|xe))?|phí)\s+(?:trễ|muộn)|late[\s-]*(?:check[\s-]*out|return|fee)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex ManualLateCharge();

    public static bool ValidTerms(string category, string json, decimal? security)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("hotelSecurityEnabled", out var flag)
            && (category != CommercialService.CategoryHotel || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || (flag.GetBoolean() && (security is not > 0 || decimal.Truncate(security.Value) != security.Value)))) return false;
        if (!root.TryGetProperty("lateFeePerHour", out _))
            return !root.TryGetProperty("lateGraceMinutes", out _) && !root.TryGetProperty("lateFeeCap", out _);
        return category is CommercialService.CategoryHotel or CommercialService.CategoryVehicle && Parse(root) != null;
    }

    private static LateFeePolicy? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("lateFeePerHour", out var rate)
            || rate.ValueKind != JsonValueKind.Number || !rate.TryGetInt32(out var perHour) || perHour is <= 0 or > MaxPerUnit)
            return null;
        int grace = 0, cap = 0;
        if (root.TryGetProperty("lateGraceMinutes", out var g)
            && (g.ValueKind != JsonValueKind.Number || !g.TryGetInt32(out grace) || grace is < 0 or > 1440)) return null;
        if (root.TryGetProperty("lateFeeCap", out var c)
            && (c.ValueKind != JsonValueKind.Number || !c.TryGetInt32(out cap) || cap is <= 0 or > MaxPerUnit)) return null;
        return new(perHour, grace, cap == 0 ? null : cap);
    }

    public decimal Charge(DateTimeOffset? end, DateTimeOffset returned, int units)
    {
        if (end == null || units <= 0) return 0;
        var ticks = (returned - end.Value).Ticks - TimeSpan.FromMinutes(GraceMinutes).Ticks;
        if (ticks <= 0) return 0;
        var hours = 1 + (ticks - 1) / TimeSpan.TicksPerHour;
        var perUnit = (decimal)hours * PerHour;
        return (Cap is int limit ? Math.Min(perUnit, limit) : perUnit) * units;
    }

    public static ReturnTerms For(CommercialService service)
    {
        var vehicle = service.ServiceCategory == CommercialService.CategoryVehicle;
        if (!vehicle && service.ServiceCategory != CommercialService.CategoryHotel) return new(0, null);
        var security = service.RefundableDepositAmount ?? 0;
        try
        {
            using var doc = JsonDocument.Parse(service.AttributesJson ?? "{}");
            var root = doc.RootElement;
            var enabled = vehicle || (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("hotelSecurityEnabled", out var flag)
                && flag.ValueKind == JsonValueKind.True);
            return new(enabled ? security : 0, Parse(root));
        }
        catch (JsonException)
        {
            return new(vehicle ? security : 0, null);
        }
    }
}

public sealed record ReturnTerms(decimal SecurityPerUnit, LateFeePolicy? Policy)
{
    public string Code => FormattableString.Invariant($"{SecurityPerUnit:0.##}-{Policy?.PerHour ?? 0}-{Policy?.GraceMinutes ?? 0}-{Policy?.Cap ?? 0}");

    public bool Matches(string? expected, bool hotel) =>
        expected == null ? Policy == null && (!hotel || SecurityPerUnit == 0) : expected == Code;

    public bool Fits(int units, decimal balance) => units > 0
        && SecurityPerUnit * units + balance <= ServiceBooking.MaximumAmount;
}