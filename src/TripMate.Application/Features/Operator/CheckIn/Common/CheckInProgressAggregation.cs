using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.CheckIn.Common;

/// <summary>
/// Shared boarding-progress aggregation for a tour departure (D1), used by the scan response, the
/// standalone progress query, and the departures overview. CheckedIn counts actual per-participant
/// presence (commerce.BookingParticipantCheckIns) rather than the ticket's single-use scan state, so
/// a 10-person booking with one scanned ticket but only 3 confirmed-present participants reports 3,
/// not 10.
/// </summary>
public static class CheckInProgressAggregation
{
    public static async Task<(int TotalEligible, int CheckedIn, int Waiting)> ComputeAsync(
        IApplicationDbContext dbContext,
        long scheduleId,
        CancellationToken cancellationToken)
    {
        var totalEligible = await dbContext.Bookings.AsNoTracking()
            .Where(b => b.TourScheduleId == scheduleId
                && (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed)
                && b.PaymentStatus == PaymentStatus.Paid)
            .SumAsync(b => (int?)b.Quantity, cancellationToken) ?? 0;

        var checkedIn = await (
            from c in dbContext.BookingParticipantCheckIns.AsNoTracking()
            join b in dbContext.Bookings.AsNoTracking() on c.BookingId equals b.Id
            where b.TourScheduleId == scheduleId
                && (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Completed)
                && b.PaymentStatus == PaymentStatus.Paid
            select c.Id
        ).CountAsync(cancellationToken);

        var waiting = Math.Max(0, totalEligible - checkedIn);
        return (totalEligible, checkedIn, waiting);
    }
}