using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.Booking;

internal enum VehicleAvailabilityResult { Available, MissingSlot, Full }

internal static class VehicleAvailability
{
    // The lock is transaction-owned. A real pickup is always in the future. Take this
    // service-wide key before any pickup key, including when a provider edits a slot.
    internal static Task LockAsync(IServiceProviderRequestLock locks, long serviceId, CancellationToken token) =>
        locks.AcquireAvailabilityAsync(serviceId, DateTimeOffset.UnixEpoch, token);

    internal static async Task<bool> CanHoldAsync(IApplicationDbContext db, IServiceProviderRequestLock locks,
        ServiceBooking booking, CancellationToken token)
    {
        await LockAsync(locks, booking.ServiceId, token);
        foreach (var day in CommercialServiceBookingHandler.OccupiedDays(booking.Service, booking.StartAtUtc, booking.EndAtUtc))
            await locks.AcquireAvailabilityAsync(booking.ServiceId, day, token);
        return await CheckAsync(db, booking.Service, booking.StartAtUtc, booking.EndAtUtc, booking.Quantity, token)
            == VehicleAvailabilityResult.Available;
    }

    private readonly record struct Segment(DateTimeOffset Slot, DateTimeOffset End, int Quantity);

    internal const int MaximumRentalDays = 30;

    private static async Task<List<Segment>> HeldSegmentsAsync(IApplicationDbContext db, CommercialService service,
        DateTimeOffset start, DateTimeOffset until, CancellationToken token)
    {
        var held = await db.ServiceBookings.AsNoTracking()
            .Where(b => b.ServiceId == service.Id
                && (b.Status == ServiceBooking.Confirmed || b.Status == ServiceBooking.AwaitingPayment)
                && b.StartAtUtc < until && (b.EndAtUtc == null ? b.StartAtUtc >= start : b.EndAtUtc > start))
            .Select(b => new { b.StartAtUtc, b.EndAtUtc, b.Quantity })
            .ToListAsync(token);

        var segments = new List<Segment>();
        foreach (var booking in held)
        {
            var days = CommercialServiceBookingHandler.OccupiedDays(service, booking.StartAtUtc, booking.EndAtUtc);
            var finish = booking.EndAtUtc ?? booking.StartAtUtc.AddTicks(1);
            segments.AddRange(Split(days, finish, booking.Quantity).Where(s => s.Slot < until && s.End > start));
        }
        return segments;
    }

    private static IEnumerable<Segment> Split(DateTimeOffset[] days, DateTimeOffset end, int units)
    {
        for (var i = 0; i < days.Length; i++)
            yield return new Segment(days[i], i + 1 < days.Length ? days[i + 1] : end, units);
    }

    private static IEnumerable<(DateTimeOffset At, int Delta, DateTimeOffset Slot)> Changes(List<Segment> segments) =>
        segments.SelectMany(s => new[] { (At: s.Slot, Delta: s.Quantity, s.Slot), (At: s.End, Delta: -s.Quantity, s.Slot) })
            .OrderBy(e => e.At).ThenBy(e => e.Delta);

    internal static async Task<bool> ExceedsPublishedLimitAsync(IApplicationDbContext db, CommercialService service,
        DateTimeOffset slot, int proposed, CancellationToken token)
    {
        // One daily segment or, for hourly rentals, the maximum accepted rental period.
        var days = service.PriceUnit == CommercialService.PriceUnitPerDay ? 1 : MaximumRentalDays;
        var segments = await HeldSegmentsAsync(db, service, slot, slot.AddDays(days), token);
        var until = segments.Where(s => s.Slot == slot).Select(s => s.End).DefaultIfEmpty(slot).Max();
        long used = 0;
        foreach (var change in Changes(segments))
        {
            if (change.At >= until) break;
            used += change.Delta;
            if (change.At >= slot && change.Delta > 0 && used > proposed) return true;
        }
        return false;
    }

    // Caller holds the service-wide lock through SaveChanges/commit.
    internal static async Task<VehicleAvailabilityResult> CheckAsync(IApplicationDbContext db,
        CommercialService service, DateTimeOffset start, DateTimeOffset? end, int quantity, CancellationToken token)
    {
        // Legacy bookings without a return time occupy only their exact pickup instant.
        var until = end ?? start.AddTicks(1);
        var segments = await HeldSegmentsAsync(db, service, start, until, token);
        var required = CommercialServiceBookingHandler.OccupiedDays(service, start, end);
        segments.AddRange(Split(required, until, quantity));

        var keys = segments.Select(s => s.Slot).Distinct().ToArray();
        var limits = await db.ServiceAvailability.AsNoTracking()
            .Where(s => s.ServiceId == service.Id && keys.Contains(s.StartsAtUtc))
            .ToDictionaryAsync(s => s.StartsAtUtc, s => s.Quantity, token);
        if (required.Any(day => limits.GetValueOrDefault(day) == 0))
            return VehicleAvailabilityResult.MissingSlot;

        // A hold can have a smaller published fleet than the new pickup. Honour both.
        // At equal timestamps process returns before pickups so adjacent rentals fit.
        var active = new SortedDictionary<int, int>();
        long used = 0;
        foreach (var change in Changes(segments))
        {
            used += change.Delta;
            // Old bookings without a published slot still contribute to the occupied quantity.
            if (limits.TryGetValue(change.Slot, out var limit))
            {
                var count = active.GetValueOrDefault(limit) + Math.Sign(change.Delta);
                if (count == 0) active.Remove(limit);
                else active[limit] = count;
            }
            if (change.At >= start && change.Delta > 0 && active.Count > 0 && used > active.First().Key)
                return VehicleAvailabilityResult.Full;
        }
        return VehicleAvailabilityResult.Available;
    }
}
