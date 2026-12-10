using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.CommercialServices.Payments;

/// <summary>
/// TM-231: closes a booking's open payment links locally when the booking leaves <c>AwaitingPayment</c> (expiry, or a
/// cancellation by either party). No remote cancel is needed: every link is created with
/// <c>expiredAt = min(15 min, deadline)</c>. A payment that still arrives afterwards is recorded by
/// <see cref="ServicePaymentCompletion"/> and ends in a refund (C10), so no money is dropped.
/// </summary>
internal static class ServicePaymentAttemptCloser
{
    public static async Task CloseOpenAsync(IApplicationDbContext db, long bookingId, DateTimeOffset now,
        CancellationToken token)
    {
        var open = await db.ServicePaymentAttempts
            .Where(attempt => attempt.ServiceBookingId == bookingId
                && (attempt.Status == ServicePaymentAttempt.Creating || attempt.Status == ServicePaymentAttempt.Pending))
            .ToListAsync(token);
        foreach (var attempt in open)
        {
            if (attempt.Status == ServicePaymentAttempt.Pending) attempt.Expire(now);
            else attempt.Cancel(now);
        }
    }
}