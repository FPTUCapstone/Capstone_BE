using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;

using static TripMate.Application.Features.CommercialServices.Booking.ServiceCapacity;

namespace TripMate.Application.Features.CommercialServices.Booking;

/// <summary>Vehicle-specific pickup constraints used by the shared capacity check.</summary>
internal static class VehicleAvailability
{
    internal const int MaximumRentalDays = 30;

    internal static IEnumerable<Hold> Segments(DateTimeOffset[] days, DateTimeOffset end, int units)
    {
        for (var i = 0; i < days.Length; i++)
            yield return new Hold(days[i], i + 1 < days.Length ? days[i + 1] : end, units);
    }

    internal static async Task ApplyPickupLimitsAsync(IApplicationDbContext db, long serviceId, List<Hold> holds,
        List<Slot> slots, DateTimeOffset start, CancellationToken token)
    {
        // The calendar query includes the preceding day. Longer hourly rentals may have started even earlier.
        var limits = slots.ToDictionary(slot => slot.At, slot => slot.Quantity);
        var earlier = holds.Select(h => h.Start).Where(at => at < start && !limits.ContainsKey(at)).Distinct().ToArray();
        if (earlier.Length > 0)
        {
            var previous = await db.ServiceAvailability.AsNoTracking()
                .Where(s => s.ServiceId == serviceId && earlier.Contains(s.StartsAtUtc))
                .Select(s => new { s.StartsAtUtc, s.Quantity }).ToListAsync(token);
            foreach (var slot in previous) limits[slot.StartsAtUtc] = slot.Quantity;
        }

        // A legacy hold without a published pickup still occupies its units.
        for (var i = 0; i < holds.Count; i++)
            if (limits.TryGetValue(holds[i].Start, out var limit))
                holds[i] = holds[i] with { PickupLimit = limit };
    }

    internal static async Task<bool> ExceedsPublishedLimitAsync(IApplicationDbContext db, CommercialService service,
        DateTimeOffset slot, int proposed, CancellationToken token)
    {
        var days = service.PriceUnit == CommercialService.PriceUnitPerDay ? 1 : MaximumRentalDays;
        var horizon = slot > DateTimeOffset.MaxValue.AddDays(-days) ? DateTimeOffset.MaxValue : slot.AddDays(days);
        var held = await HeldAsync(db, service, slot, horizon, null, token);
        var until = held.Where(h => h.Start == slot).Select(h => h.End).DefaultIfEmpty(slot).Max();
        if (until <= slot) return false;

        // Only this pickup's proposed limit is being changed. Check peak usage until its last segment ends.
        return Remaining([new Slot(slot, proposed)], held, slot, until) < 0;
    }
}