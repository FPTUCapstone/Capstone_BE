using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Admin.StatisticalReports.GetTrends;

public sealed class GetStatisticalTrendsQueryHandler(
    IApplicationDbContext db,
    ICurrentUserService currentUser)
    : IRequestHandler<GetStatisticalTrendsQuery, Result<StatisticalTrendsDto>>
{
    public async Task<Result<StatisticalTrendsDto>> Handle(GetStatisticalTrendsQuery request, CancellationToken ct)
    {
        if (currentUser.UserId is null || currentUser.Role != nameof(UserRole.Administrator))
            return Result.Failure<StatisticalTrendsDto>("forbidden", "Administrator access is required.");

        var closedMonths = await db.ClosedStatisticalPeriods.AsNoTracking()
            .Where(p => p.PeriodKey.Length == 7 && !p.PeriodKey.Contains("Q"))
            .OrderBy(p => p.PeriodKey)
            .ToListAsync(ct);

        var months = new List<MonthlyTrendPointDto>();

        foreach (var period in closedMonths)
        {
            var periodStart = period.StartDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var periodEnd = period.EndDate.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var startOffset = new DateTimeOffset(periodStart, TimeSpan.Zero);
            var endOffset = new DateTimeOffset(periodEnd, TimeSpan.Zero);

            var userCounts = await db.Users.AsNoTracking()
                .Where(u => u.CreatedAtUtc >= startOffset && u.CreatedAtUtc < endOffset)
                .GroupBy(u => u.Role)
                .Select(g => new { Role = g.Key, Count = g.Count() })
                .ToListAsync(ct);

            int travelers = userCounts.Where(x => x.Role == UserRole.Traveler).Sum(x => x.Count);
            int operators = userCounts.Where(x => x.Role == UserRole.TourOperator).Sum(x => x.Count);
            int staff = userCounts.Where(x => x.Role is UserRole.Staff or UserRole.Administrator).Sum(x => x.Count);

            var bookingCounts = await db.Bookings.AsNoTracking()
                .Where(b => b.BookedAtUtc >= startOffset && b.BookedAtUtc < endOffset)
                .GroupBy(b => b.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync(ct);

            int totalBookings = bookingCounts.Sum(x => x.Count);
            int completedBookings = bookingCounts.Where(x => x.Status == BookingStatus.Completed).Sum(x => x.Count);
            int cancelledBookings = bookingCounts.Where(x => x.Status == BookingStatus.Cancelled).Sum(x => x.Count);

            var payments = await db.PaymentTransactions.AsNoTracking()
                .Where(p => p.TransactionType == Domain.Entities.PaymentTransaction.TypePayment
                    && p.Status == PaymentTransactionStatus.Success
                    && (p.SucceededAtUtc ?? p.CreatedAtUtc) >= startOffset
                    && (p.SucceededAtUtc ?? p.CreatedAtUtc) < endOffset)
                .Select(p => new { p.Amount, CommissionRate = p.CommissionRateApplied ?? 0m })
                .ToListAsync(ct);

            decimal grossRevenue = payments.Sum(p => p.Amount);
            decimal commission = payments.Sum(p => Math.Round(p.Amount * p.CommissionRate / 100m, 2));

            decimal refunds = await db.Refunds.AsNoTracking()
                .Where(r => r.Status == RefundStatus.Processed
                    && r.ProcessedAtUtc != null
                    && r.ProcessedAtUtc >= startOffset
                    && r.ProcessedAtUtc < endOffset)
                .SumAsync(r => r.Amount, ct);

            int activeTours = await db.Tours.AsNoTracking()
                .Where(t => t.Status == TourStatus.Approved)
                .Where(t => t.Schedules.Any(s => s.StartAtUtc >= startOffset && s.StartAtUtc < endOffset))
                .CountAsync(ct);

            int newReviews = await db.Reviews.AsNoTracking()
                .Where(r => r.CreatedAtUtc >= startOffset && r.CreatedAtUtc < endOffset)
                .CountAsync(ct);

            string label = FormatMonthLabel(period.PeriodKey);

            months.Add(new MonthlyTrendPointDto(
                period.PeriodKey, label,
                travelers + operators + staff, travelers, operators,
                totalBookings, completedBookings, cancelledBookings,
                grossRevenue, commission, refunds,
                activeTours, newReviews));
        }

        return Result.Success(new StatisticalTrendsDto(months));
    }

    private static string FormatMonthLabel(string periodKey)
    {
        if (periodKey.Length == 7 && int.TryParse(periodKey[5..], out int month))
        {
            string[] names = ["", "Th1", "Th2", "Th3", "Th4", "Th5", "Th6", "Th7", "Th8", "Th9", "Th10", "Th11", "Th12"];
            return month is >= 1 and <= 12 ? $"{names[month]} {periodKey[..4]}" : periodKey;
        }
        return periodKey;
    }
}
