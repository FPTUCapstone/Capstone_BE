using System.Collections.Concurrent;

using TripMate.Application.Features.Traveler.Invoices.Common;

namespace TripMate.Infrastructure.Services;

public sealed class BookingInvoiceEmailCooldown : IBookingInvoiceEmailCooldown
{
    public static readonly TimeSpan CooldownWindow = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<long, DateTimeOffset> _lastSentByBooking = new();

    public bool TryAcquire(long bookingId, DateTimeOffset nowUtc, out int retryAfterSeconds)
    {
        var now = nowUtc.ToUniversalTime();
        while (true)
        {
            if (_lastSentByBooking.TryGetValue(bookingId, out var lastSent))
            {
                var elapsed = now - lastSent;
                if (elapsed < CooldownWindow)
                {
                    retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((CooldownWindow - elapsed).TotalSeconds));
                    return false;
                }

                if (_lastSentByBooking.TryUpdate(bookingId, now, lastSent))
                {
                    retryAfterSeconds = 0;
                    return true;
                }
            }
            else if (_lastSentByBooking.TryAdd(bookingId, now))
            {
                retryAfterSeconds = 0;
                return true;
            }
        }
    }

    public void Release(long bookingId, DateTimeOffset acquiredAtUtc)
    {
        var expected = acquiredAtUtc.ToUniversalTime();
        _lastSentByBooking.TryRemove(new KeyValuePair<long, DateTimeOffset>(bookingId, expected));
    }
}
