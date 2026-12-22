using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.Booking;

public enum ServiceCapacityResult
{
    Fits,
    NoSlot,
    Full,
}

/// <summary>
/// Capacity of a slot-based service (Vehicle, Restaurant) over the whole time a booking holds it, and of a hotel room
/// type night by night. One rule for the calendar, submit, accept, payment reinstatement, suggestions and changes.
/// <para>
/// A published slot is the capacity in force from its start until the next published slot. A booking fits when every
/// occupied slot day is published and, at every instant in <c>[start, OccupiedUntil)</c>, the units held by Confirmed
/// and AwaitingPayment bookings plus the new quantity fit the slot in force, including slots that start inside the
/// window (a later slot reduced or closed limits an earlier long booking).
/// </para>
/// </summary>
public static class ServiceCapacity
{
    /// <summary>
    /// The instant used as the service-wide availability lock. Every capacity decision of a service takes it before any
    /// per-slot lock, so overlapping bookings that start at different slots are serialised and the lock order is fixed.
    /// </summary>
    public static readonly DateTimeOffset ServiceWideLockInstant = DateTimeOffset.UnixEpoch;

    internal readonly record struct Slot(DateTimeOffset At, int Quantity);
    internal readonly record struct Hold(DateTimeOffset Start, DateTimeOffset End, int Quantity, int? PickupLimit = null);

    /// <summary>
    /// The smallest free capacity over <c>[start, until)</c>. The slot in force at an instant is the latest slot at or
    /// before it; before the first slot, the first slot of the window applies (early seating).
    /// </summary>
    internal static int Remaining(IReadOnlyList<Slot> slots, IReadOnlyList<Hold> held, DateTimeOffset start, DateTimeOffset until)
    {
        var ordered = slots.OrderBy(slot => slot.At).ToList();
        var points = held.Select(item => item.Start).Concat(ordered.Select(slot => slot.At))
            .Where(point => point > start && point < until).Append(start).Distinct();
        var remaining = int.MaxValue;
        foreach (var point in points)
        {
            var inForce = ordered.LastOrDefault(slot => slot.At <= point);
            var limit = inForce != default ? inForce.Quantity : ordered.FirstOrDefault(slot => slot.At >= start).Quantity;
            // An increase at a later slot cannot expand a fleet already promised at a lower pickup limit.
            long used = 0;
            foreach (var item in held)
            {
                if (item.Start > point || item.End <= point) continue;
                used += item.Quantity;
                if (item.PickupLimit is int pickupLimit) limit = Math.Min(limit, pickupLimit);
            }
            remaining = Math.Min(remaining, (int)Math.Max(int.MinValue, limit - used));
            if (remaining < 0) break;
        }
        return remaining;
    }

    /// <summary>Booking windows can touch, but a late vehicle cannot be handed over twice.
    /// Count only physical possession, not pending settlement after the vehicle is back.</summary>
    internal static async Task<bool> CanHandOverAsync(IApplicationDbContext db, IServiceProviderRequestLock locks,
        ServiceBooking booking, DateTimeOffset now, CancellationToken token)
    {
        await locks.AcquireAvailabilityAsync(booking.ServiceId, ServiceWideLockInstant, token);
        var others = db.ServiceBookings.AsNoTracking().Where(b => b.ServiceId == booking.ServiceId
            && b.Id != booking.Id && b.Status == ServiceBooking.Confirmed && b.StartAtUtc <= now && b.FulfilmentJson != null);
        long outOnHire = 0;
        await foreach (var other in others.AsAsyncEnumerable().WithCancellation(token))
        {
            if (other.ReadUse()?.Stage is "Receipt" or "Active" or "Correct")
                outOnHire += other.Quantity;
        }
        if (outOnHire == 0) return true;

        // TM-253 service terms §3.5: a slot with no quantity is closed to new bookings, not a fleet without vehicles,
        // so only open slots tell how many vehicles the provider runs.
        var slots = db.ServiceAvailability.AsNoTracking().Where(s => s.ServiceId == booking.ServiceId && s.Quantity > 0);
        var pickupLimit = await slots.Where(s => s.StartsAtUtc == booking.StartAtUtc)
            .Select(s => (int?)s.Quantity).SingleOrDefaultAsync(token);
        var currentLimit = await slots.Where(s => s.StartsAtUtc <= now).OrderByDescending(s => s.StartsAtUtc)
            .Select(s => (int?)s.Quantity).FirstOrDefaultAsync(token);
        if (currentLimit is not int current) return false;
        return outOnHire + booking.Quantity <= Math.Min(pickupLimit ?? current, current);
    }

    public static async Task<ServiceCapacityResult> CheckAsync(IApplicationDbContext db,
        IServiceProviderRequestLock locks, CommercialService service, DateTimeOffset startsAt, DateTimeOffset? endsAt,
        int quantity, CancellationToken token, long? excludeBookingId = null, bool requireSlots = true)
    {
        await locks.AcquireAvailabilityAsync(service.Id, ServiceWideLockInstant, token);
        var days = CommercialServiceBookingHandler.OccupiedDays(service, startsAt, endsAt);
        foreach (var day in days) await locks.AcquireAvailabilityAsync(service.Id, day, token);

        var until = ServiceBooking.OccupiedUntil(startsAt, endsAt, service.ServiceCategory);
        var slots = await SlotsAsync(db, service.Id, startsAt, until, token);
        // An extension need not republish an existing pickup, but newly occupied rental days must be open.
        var requiredDays = requireSlots ? days : Array.Empty<DateTimeOffset>();
        if (!requireSlots && days.Length > 1 && excludeBookingId is long id)
        {
            var oldEnd = await db.ServiceBookings.AsNoTracking().Where(b => b.Id == id && b.ServiceId == service.Id)
                .Select(b => b.EndAtUtc).SingleOrDefaultAsync(token);
            requiredDays = days.Where(day => oldEnd == null || day >= oldEnd).ToArray();
        }
        if (requiredDays.Any(day => !slots.Any(slot => slot.At == day && slot.Quantity > 0)))
            return ServiceCapacityResult.NoSlot;
        if (slots.Count == 0) return ServiceCapacityResult.NoSlot;
        var held = await HeldAsync(db, service, startsAt, until, excludeBookingId, token);
        if (service.ServiceCategory == CommercialService.CategoryVehicle)
        {
            // Include the requested pickup limits, without subtracting its units a second time.
            held.AddRange(VehicleAvailability.Segments(days, until, 0));
            await VehicleAvailability.ApplyPickupLimitsAsync(db, service.Id, held, slots, startsAt, token);
        }
        return Remaining(slots, held, startsAt, until) >= quantity ? ServiceCapacityResult.Fits : ServiceCapacityResult.Full;
    }

    /// <summary>Published slots that can be in force during <c>[start, until)</c>: those inside it plus the day before.</summary>
    internal static async Task<List<Slot>> SlotsAsync(IApplicationDbContext db, long serviceId, DateTimeOffset start,
        DateTimeOffset until, CancellationToken token) =>
        (await db.ServiceAvailability.AsNoTracking()
            .Where(slot => slot.ServiceId == serviceId && slot.StartsAtUtc >= start.AddDays(-1) && slot.StartsAtUtc < until)
            .Select(slot => new { slot.StartsAtUtc, slot.Quantity }).ToListAsync(token))
        .Select(slot => new Slot(slot.StartsAtUtc, slot.Quantity)).ToList();

    /// <summary>Units held by Confirmed and AwaitingPayment bookings that overlap <c>[start, until)</c>.</summary>
    internal static async Task<List<Hold>> HeldAsync(IApplicationDbContext db, CommercialService service,
        DateTimeOffset start, DateTimeOffset until, long? excludeBookingId, CancellationToken token)
    {
        // A booking without an end holds at most the default restaurant duration.
        var earliestOpenEnded = start - ServiceBooking.RestaurantDefaultDuration;
        var rows = await db.ServiceBookings.AsNoTracking()
            .Where(booking => booking.ServiceId == service.Id
                && (booking.Status == ServiceBooking.Confirmed || booking.Status == ServiceBooking.AwaitingPayment)
                && booking.Id != (excludeBookingId ?? 0)
                && booking.StartAtUtc < until
                && (booking.EndAtUtc != null ? booking.EndAtUtc > start : booking.StartAtUtc >= earliestOpenEnded))
            .Select(booking => new { booking.StartAtUtc, booking.EndAtUtc, booking.Quantity })
            .ToListAsync(token);
        if (service.ServiceCategory == CommercialService.CategoryVehicle)
            return rows.SelectMany(row => VehicleAvailability.Segments(
                    CommercialServiceBookingHandler.OccupiedDays(service, row.StartAtUtc, row.EndAtUtc),
                    row.EndAtUtc ?? row.StartAtUtc.AddTicks(1), row.Quantity))
                .Where(hold => hold.Start < until && hold.End > start).ToList();

        return rows.Select(row => new Hold(row.StartAtUtc,
                ServiceBooking.OccupiedUntil(row.StartAtUtc, row.EndAtUtc, service.ServiceCategory), row.Quantity))
            .Where(hold => hold.End > start).ToList();
    }

    /// <summary>
    /// Hotel rooms night by night: for every night of the stay (check-out day excluded) the rooms held by Confirmed and
    /// AwaitingPayment stays of this room type plus <paramref name="rooms"/> must not exceed the room count. A room type
    /// without a count keeps the TM-231 P8 behaviour (the provider checks rooms when deciding).
    /// </summary>
    public static async Task<ServiceCapacityResult> CheckStayAsync(IApplicationDbContext db,
        IServiceProviderRequestLock locks, CommercialService service, DateTimeOffset checkIn, DateTimeOffset checkOut,
        int rooms, CancellationToken token, long? excludeBookingId = null)
    {
        await locks.AcquireAvailabilityAsync(service.Id, ServiceWideLockInstant, token);
        if (service.Capacity is not int total) return ServiceCapacityResult.Fits;
        var first = ServiceBooking.VietnamDate(checkIn);
        var last = ServiceBooking.VietnamDate(checkOut);
        if (last <= first || rooms > total) return ServiceCapacityResult.Full;
        var stays = await db.ServiceBookings.AsNoTracking()
            .Where(booking => booking.ServiceId == service.Id
                && (booking.Status == ServiceBooking.Confirmed || booking.Status == ServiceBooking.AwaitingPayment)
                && booking.Id != (excludeBookingId ?? 0)
                && booking.StartAtUtc < checkOut && booking.EndAtUtc > checkIn)
            .Select(booking => new { booking.StartAtUtc, booking.EndAtUtc, booking.Quantity })
            .ToListAsync(token);
        for (var night = first; night < last; night = night.AddDays(1))
        {
            var held = stays.Where(stay => ServiceBooking.VietnamDate(stay.StartAtUtc) <= night
                    && ServiceBooking.VietnamDate(stay.EndAtUtc!.Value) > night)
                .Sum(stay => stay.Quantity);
            if (held + rooms > total) return ServiceCapacityResult.Full;
        }
        return ServiceCapacityResult.Fits;
    }

    /// <summary>The check that applies to the service's category (hotel nights, otherwise slots over the window).</summary>
    public static Task<ServiceCapacityResult> CheckAnyAsync(IApplicationDbContext db, IServiceProviderRequestLock locks,
        CommercialService service, DateTimeOffset start, DateTimeOffset? end, int quantity, CancellationToken token,
        long? excludeBookingId = null, bool requireSlots = true) =>
        service.ServiceCategory == CommercialService.CategoryHotel
            ? end is DateTimeOffset checkOut
                ? CheckStayAsync(db, locks, service, start, checkOut, quantity, token, excludeBookingId)
                : Task.FromResult(ServiceCapacityResult.Full)
            : CheckAsync(db, locks, service, start, end, quantity, token, excludeBookingId, requireSlots);
}